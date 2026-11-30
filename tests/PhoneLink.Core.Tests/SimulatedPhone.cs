using System.Net;
using System.Net.Sockets;
using PhoneLink.Adb;
using PhoneLink.Core;
using PhoneLink.Protocol;

namespace PhoneLink.Core.Tests;

/// <summary>
/// Speaks the PhoneLink protocol over a loopback socket, standing in for the phone.
/// Lets the whole desktop pipeline run in CI without an Android device.
/// </summary>
public sealed class SimulatedPhone : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<IProtocolMessage> _received = new();
    private readonly TaskCompletionSource<bool> _shutdownSeen = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Label the simulated server reports in its handshake ack.</summary>
    public string ServerLabel { get; set; } = "simulated phone";

    public SimulatedPhone(int port)
    {
        Port = port;
        _listener = new TcpListener(IPAddress.Loopback, port);
    }

    public int Port { get; }
    public int VideoPacketsToSend { get; set; } = 4;
    public bool FailBeforeConnect { get; set; }
    public string? LastHandshakeMessage { get; private set; }
    public Task RunTask { get; private set; } = Task.CompletedTask;

    public IReadOnlyList<IProtocolMessage> Received
    {
        get { lock (_received) return _received.ToList(); }
    }

    public static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    public void Start()
    {
        if (FailBeforeConnect) return;
        _listener.Start();
        RunTask = Task.Run(() => RunAsync(_cts.Token));
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var client = await _listener.AcceptTcpClientAsync(ct);
        client.NoDelay = true;
        await using var stream = client.GetStream();

        var handshake = await Framing.ReadAsync(stream, ct);
        if (handshake is null) return;
        var hello = HandshakeMessage.Decode(handshake.Payload.Span);
        LastHandshakeMessage = $"v{hello.Version}";
        handshake.Dispose();

        await Framing.WriteMessageAsync(stream, new HandshakeAckMessage(ProtocolConstants.Version, true, ServerLabel), ct);
        await Framing.WriteMessageAsync(stream, new DeviceInfoMessage(
            ProtocolConstants.Version, 1080, 2400, 450, VideoCodec.H264, 60, 8_000_000, 0,
            "SM-M526BR", "13", 33, "m52xq"), ct);

        for (int i = 0; i < VideoPacketsToSend; i++)
        {
            await Framing.WriteMessageAsync(stream, new VideoPacketMessage
            {
                PresentationTimeUs = i * 16_666L,
                Flags = i == 0 ? FrameFlags.KeyFrame : FrameFlags.None,
                Data = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, (byte)i, 0xAB },
            }, ct);
        }

        while (!ct.IsCancellationRequested)
        {
            var frame = await Framing.ReadAsync(stream, ct);
            if (frame is null) break;
            var message = Framing.DecodePayload(frame.Type, frame.Payload.Span);
            frame.Dispose();
            lock (_received) _received.Add(message);
            if (message is ControlMessage { Command: ControlCommand.Shutdown })
            {
                _shutdownSeen.TrySetResult(true);
                break;
            }
        }
    }

    public async Task WaitForShutdownAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        var completed = await Task.WhenAny(_shutdownSeen.Task, Task.Delay(Timeout.Infinite, cts.Token));
        if (completed != _shutdownSeen.Task) throw new TimeoutException("Phone never received a shutdown control message.");
    }

    public async Task WaitForMessagesAsync(int count, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (Received.Count >= count) return;
            await Task.Delay(20);
        }
        throw new TimeoutException($"Expected {count} input messages, received {Received.Count}.");
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { RunTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}

/// <summary>IDeviceLink backed by a <see cref="SimulatedPhone"/> instead of adb.</summary>
public sealed class FakeDeviceLink(SimulatedPhone phone) : IDeviceLink
{
    public int LocalPort { get; private set; }
    public int RemotePort { get; private set; }
    public string? LastCommand { get; private set; }
    public List<string> Launched { get; } = new();
    public List<string> ShellCommands { get; } = new();
    public bool RemovedForward { get; private set; }
    public List<(string Local, string Remote)> Pushed { get; } = new();

    /// <summary>Device path → local file, so <c>md5sum</c> can answer like the real device does.</summary>
    private readonly Dictionary<string, string> _deviceFiles = new(StringComparer.Ordinal);

    public Task ForwardAsync(int localPort, int remotePort, string serial, CancellationToken ct = default)
    {
        LocalPort = localPort;
        RemotePort = remotePort;
        return Task.CompletedTask;
    }

    public Task RemoveForwardAsync(int localPort, string serial, CancellationToken ct = default)
    {
        RemovedForward = true;
        return Task.CompletedTask;
    }

    public Task PushAsync(string serial, string localPath, string remotePath, CancellationToken ct = default)
    {
        Pushed.Add((localPath, remotePath));
        _deviceFiles[remotePath] = localPath;
        return Task.CompletedTask;
    }

    public Task<AdbResult> ShellAsync(string serial, IEnumerable<string> shellArgs, CancellationToken ct = default)
    {
        var args = shellArgs.ToList();
        ShellCommands.Add(string.Join(' ', args));

        if (args.Count == 2 && args[0] == "md5sum")
        {
            if (_deviceFiles.TryGetValue(args[1], out var local) && File.Exists(local))
                return Task.FromResult(new AdbResult(0, ServerDex.Md5Of(local) + "  " + args[1] + "\n", string.Empty));
            return Task.FromResult(new AdbResult(1, $"md5sum: {args[1]}: No such file or directory\n", string.Empty));
        }

        return Task.FromResult(new AdbResult(0, string.Empty, string.Empty));
    }

    public Task<AdbResult> LaunchAppAsync(string serial, string package, string? activity, CancellationToken ct = default)
    {
        Launched.Add(activity is null ? package : $"{package}/{activity}");
        return Task.FromResult(new AdbResult(0, "Starting: Intent", string.Empty));
    }

    public IServerProcess StartServer(string serial, string command)
    {
        LastCommand = command;
        phone.Start();
        return new FakeServerProcess();
    }

    private sealed class FakeServerProcess : IServerProcess
    {
        private readonly StringReader _stdout = new(
            "PhoneLink server starting: port=27183 codec=h264\n" +
            "Listening on 127.0.0.1:27183 (adb forward only)\n");
        private readonly StringReader _stderr = new(string.Empty);

        public TextReader StandardOutput => _stdout;
        public TextReader StandardError => _stderr;
        public bool HasExited { get; private set; }
        public int ExitCode => 0;

        public void Kill() => HasExited = true;
        public void Dispose() { }
    }
}

/// <summary>Link whose server dies immediately, used to verify error surfacing.</summary>
public sealed class DeadServerLink : IDeviceLink
{
    public Task ForwardAsync(int localPort, int remotePort, string serial, CancellationToken ct = default) => Task.CompletedTask;
    public Task RemoveForwardAsync(int localPort, string serial, CancellationToken ct = default) => Task.CompletedTask;
    private readonly Dictionary<string, string> _deviceFiles = new(StringComparer.Ordinal);

    public Task PushAsync(string serial, string localPath, string remotePath, CancellationToken ct = default)
    {
        _deviceFiles[remotePath] = localPath;
        return Task.CompletedTask;
    }

    public Task<AdbResult> ShellAsync(string serial, IEnumerable<string> shellArgs, CancellationToken ct = default)
    {
        var args = shellArgs.ToList();
        if (args.Count == 2 && args[0] == "md5sum" && _deviceFiles.TryGetValue(args[1], out var local) && File.Exists(local))
            return Task.FromResult(new AdbResult(0, ServerDex.Md5Of(local) + "  " + args[1] + "\n", string.Empty));
        return Task.FromResult(new AdbResult(0, string.Empty, string.Empty));
    }
    public Task<AdbResult> LaunchAppAsync(string serial, string package, string? activity, CancellationToken ct = default) =>
        Task.FromResult(new AdbResult(0, string.Empty, string.Empty));

    public IServerProcess StartServer(string serial, string command) => new DeadProcess();

    private sealed class DeadProcess : IServerProcess
    {
        private readonly StringReader _empty = new(string.Empty);
        public TextReader StandardOutput => _empty;
        public TextReader StandardError => _empty;
        public bool HasExited => true;
        public int ExitCode => 1;
        public void Kill() { }
        public void Dispose() { }
    }
}
