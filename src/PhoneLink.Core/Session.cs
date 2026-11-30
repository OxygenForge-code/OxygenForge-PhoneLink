using System.Net.Sockets;
using System.Threading.Channels;
using PhoneLink.Adb;
using PhoneLink.Protocol;

namespace PhoneLink.Core;

public enum SessionState { Idle, Starting, Streaming, Failed, Stopped }

public sealed class SessionFailedException : Exception
{
    public SessionFailedException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Owns one live connection to the phone: port forwarding, server process, handshake,
/// video ingest and input egress. All heavy work happens off the caller's thread.
/// </summary>
public sealed class PhoneLinkSession : IAsyncDisposable
{
    private readonly IDeviceLink _link;
    private readonly IPhoneLinkLogger _log;
    private readonly PhoneLinkSettings _settings;
    private readonly Channel<byte[]> _outbound = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _cts = new();

    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private IServerProcess? _serverProcess;
    private Task? _readerTask;
    private Task? _writerTask;
    private Task? _serverLogTask;
    private int _localPort;

    public PhoneLinkSession(IDeviceLink link, IPhoneLinkLogger log, PhoneLinkSettings settings)
    {
        _link = link;
        _settings = settings;
        _log = new ScopedLogger(log, "Session");
    }

    public SessionState State { get; private set; } = SessionState.Idle;
    public ConnectedDevice? Device { get; private set; }
    public DeviceInfoMessage? DeviceInfo { get; private set; }
    public VideoFrameQueue VideoFrames { get; } = new(3);

    public event Action<DeviceInfoMessage>? DeviceInfoReceived;
    public event Action<StatsMessage>? StatsReceived;
    public event Action<string>? RemoteLog;
    public event Action<string>? Closed;

    public string? LastError { get; private set; }

    public async Task StartAsync(ConnectedDevice device, CancellationToken ct = default)
    {
        if (State is SessionState.Starting or SessionState.Streaming)
            throw new InvalidOperationException("Session already running.");

        State = SessionState.Starting;
        Device = device;
        LastError = null;

        try
        {
            await PrepareAsync(device, ct).ConfigureAwait(false);
            State = SessionState.Streaming;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            State = SessionState.Failed;
            _log.Error("Session", $"Start failed: {ex.Message}");
            await CleanupAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task PrepareAsync(ConnectedDevice device, CancellationToken ct)
    {
        var remotePort = _settings.UseShellProjection ? _settings.ShellPort : _settings.RemotePort;
        _localPort = remotePort;
        _log.Info("Session", $"Forwarding tcp:{_localPort} -> device tcp:{remotePort} " +
                             $"({(_settings.UseShellProjection ? "app_process server" : "companion app")})");
        await _link.ForwardAsync(_localPort, remotePort, device.Serial, ct).ConfigureAwait(false);

        if (_settings.UseShellProjection)
        {
            await DeployServerAsync(device, ct).ConfigureAwait(false);
            await StopLeftoverServerAsync(device, ct).ConfigureAwait(false);
            StartServerProcess(device);
        }
        else
        {
            _log.Info("Session", "Consent mode: not starting server.dex (app_process)");
            _log.Info("Session", "On the phone open OxygenForge PhoneLink and either press Start capture " +
                                 "(accept the prompt) or, with Shizuku, press Start server as shell");
        }

        _tcp = await ConnectWithRetryAsync(ct).ConfigureAwait(false);
        _stream = _tcp.GetStream();
        _log.Info("Session", "Transport connected (USB / adb forward)");

        await HandshakeAsync(ct).ConfigureAwait(false);

        _readerTask = Task.Run(() => ReadLoopAsync(_cts.Token));
        _writerTask = Task.Run(() => WriteLoopAsync(_cts.Token));
        _log.Info("Session", "Streaming started");
    }

    private async Task DeployServerAsync(ConnectedDevice device, CancellationToken ct)
    {
        var dex = ResolveServerDex() ?? throw new InvalidOperationException(
            "server.dex is missing from this build: neither the embedded resource nor a file next to " +
            "the executable was found. Refusing to start a server of unknown version — rebuild the " +
            "app or set the path in Settings.");
        var localMd5 = ServerDex.Md5Of(dex);

        var remote = await _link
            .ShellAsync(device.Serial, ["md5sum", _settings.RemoteServerPath], ct)
            .ConfigureAwait(false);
        if (ServerDex.ParseMd5Sum(remote.StandardOutput) == localMd5)
        {
            _log.Info("Session", $"server.dex on the device is already current ({localMd5[..8]})");
            return;
        }

        await _link.ShellAsync(device.Serial, ["mkdir", "-p", "/data/local/tmp/oxygenforge"], ct).ConfigureAwait(false);
        _log.Info("Session", $"Pushing {Path.GetFileName(dex)} ({new FileInfo(dex).Length / 1024} KB, {localMd5[..8]})");
        await _link.PushAsync(device.Serial, dex, _settings.RemoteServerPath, ct).ConfigureAwait(false);

        var verify = await _link
            .ShellAsync(device.Serial, ["md5sum", _settings.RemoteServerPath], ct)
            .ConfigureAwait(false);
        var remoteMd5 = ServerDex.ParseMd5Sum(verify.StandardOutput);
        if (remoteMd5 != localMd5)
        {
            throw new InvalidOperationException(
                $"server.dex did not arrive intact on the device (expected {localMd5}, found {remoteMd5 ?? "nothing"}). " +
                "Check the USB cable and that the phone is unlocked.");
        }
        _log.Info("Session", "server.dex verified on the device");
    }

    /// <summary>Locates server.dex: explicit setting, then the file layout, then the embedded copy.</summary>
    public string? ResolveServerDex() => ServerDex.Resolve(_settings.ServerDexPath);

    /// <summary>
    /// Kills a server left behind by a previous session. Without this the old process keeps the
    /// forwarded port and the desktop silently talks to the old build — which looks exactly like
    /// "the fix did nothing".
    /// </summary>
    private const string ServerNiceName = "oxygenforge-server";

    private async Task StopLeftoverServerAsync(ConnectedDevice device, CancellationToken ct)
    {
        // One ps dump, then a kill per PID. The previous version spawned a grep for every entry in
        // /proc — roughly a thousand processes on a phone — and the session appeared to hang.
        try
        {
            var ps = await _link.ShellAsync(device.Serial, ["ps", "-A"], ct).ConfigureAwait(false);
            var pids = AdbOutputParser.ParsePids(ps.StandardOutput, ServerNiceName);

            foreach (var pid in pids)
            {
                await _link.ShellAsync(device.Serial, ["kill", "-9", pid.ToString()], ct).ConfigureAwait(false);
                _log.Info("Session", $"Stopped a leftover server process (pid {pid})");
            }
        }
        catch (Exception ex)
        {
            _log.Warn("Session", "Could not check for a leftover server: " + ex.Message);
        }
    }

    private void StartServerProcess(ConnectedDevice device)
    {
        var args = string.Join(' ',
            $"--port={_settings.ShellPort}",
            $"--codec={_settings.Codec}",
            $"--bitrate={_settings.BitrateMbps * 1_000_000}",
            $"--max-size={_settings.MaxSize}",
            $"--max-fps={_settings.MaxFps}",
            $"--display={(_settings.MirrorPhysicalDisplay ? 0 : 1)}",
            $"--log={(_settings.VerboseLogging ? "verbose" : "info")}");

        // The nice-name is what makes the process identifiable in `ps`: without it the NAME column is
        // the class name truncated to "org.oxygenforge", which is exactly the companion app's own
        // name — a cleanup sweep could not tell the server from the app.
        var command =
            $"CLASSPATH={_settings.RemoteServerPath} app_process /system/bin --nice-name={ServerNiceName} " +
            $"org.oxygenforge.phonelink.server.Server {args}";
        _log.Info("Session", $"Starting Android server: {command}");

        _serverProcess = _link.StartServer(device.Serial, command);
        var process = _serverProcess;
        _serverLogTask = Task.Run(async () =>
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    var line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
                    if (line is null) break;
                    HandleServerLine(line);
                }
                var err = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(err))
                {
                    foreach (var line in err.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                        HandleServerLine(line);
                }
            }
            catch (Exception ex)
            {
                _log.Debug("Session", $"Server log reader ended: {ex.Message}");
            }
        });
    }

    private void HandleServerLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var text = line.TrimEnd();

        // The server's own output used to be logged at Debug, which the Logs view never shows, so a
        // FATAL on the phone was invisible. Only the once-per-second stats line stays at Debug.
        if (text.StartsWith("stats:", StringComparison.Ordinal))
        {
            _log.Debug("Android", text);
        }
        else if (text.StartsWith("FATAL", StringComparison.OrdinalIgnoreCase) ||
                 text.Contains("Exception", StringComparison.Ordinal) ||
                 text.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            _log.Error("Android", text);
        }
        else
        {
            _log.Info("Android", text);
        }

        RemoteLog?.Invoke(text);
    }

    private async Task<TcpClient> ConnectWithRetryAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        Exception? last = null;
        int attempt = 0;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            attempt++;
            var client = new TcpClient();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await client.ConnectAsync("127.0.0.1", _localPort, timeout.Token).ConfigureAwait(false);
                client.NoDelay = true;
                return client;
            }
            catch (Exception ex)
            {
                last = ex;
                client.Dispose();
                if (_serverProcess is { HasExited: true })
                {
                    throw new SessionFailedException(
                        $"Android server exited with code {_serverProcess.ExitCode} before the stream connected. " +
                        "Check the log for the reason (missing dex, projection denial, or unsupported codec).");
                }
                await Task.Delay(250, ct).ConfigureAwait(false);
            }
        }

        var hint = _settings.UseShellProjection
            ? "Is 'adb forward' working and did the server start?"
            : "Consent mode: on the phone press Start capture (accept the prompt) or, with Shizuku, Start server as shell.";
        throw new SessionFailedException(
            $"Could not connect to 127.0.0.1:{_localPort} after {attempt} attempts. {hint}", last);
    }

    private async Task HandshakeAsync(CancellationToken ct)
    {
        var hello = new HandshakeMessage(ProtocolConstants.Version, RequestVideo: true, RequestAudio: _settings.StartAudio);
        await Framing.WriteMessageAsync(_stream!, hello, ct).ConfigureAwait(false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        var ackFrame = await Framing.ReadAsync(_stream!, timeout.Token).ConfigureAwait(false)
            ?? throw new SessionFailedException("Server closed the connection during handshake.");

        using (ackFrame)
        {
            if (ackFrame.Type == MessageType.Error)
            {
                var err = ErrorMessage.Decode(ackFrame.Payload.Span);
                throw new SessionFailedException($"Server rejected the session: {err.Message} (code {err.Code})");
            }

            if (ackFrame.Type != MessageType.HandshakeAck)
                throw new SessionFailedException($"Expected HandshakeAck, received {ackFrame.Type}.");

            var ack = HandshakeAckMessage.Decode(ackFrame.Payload.Span);
            if (!ack.Accepted)
                throw new SessionFailedException($"Server refused handshake: {ack.Message}");
            if (ack.Version != ProtocolConstants.Version)
                _log.Warn("Session", $"Protocol version mismatch: PC={ProtocolConstants.Version}, phone={ack.Version}");
            _log.Info("Session", $"Handshake OK (protocol v{ack.Version}) {ack.Message}");

            // A peer that identifies as the other component means the forward landed on the wrong
            // server: the capture path is then not the one the user asked for.
            var peerIsCompanion = ack.Message.Contains("Companion", StringComparison.OrdinalIgnoreCase);
            if (_settings.UseShellProjection && peerIsCompanion)
            {
                throw new SessionFailedException(
                    $"Connected to the companion app instead of the app_process server. " +
                    $"The phone's companion app is holding port {_localPort}; stop its capture service " +
                    $"on the phone and start the stream again.");
            }

            var peerIsShellServer = ack.Message.Contains("display mirroring", StringComparison.OrdinalIgnoreCase);
            if (!_settings.UseShellProjection && peerIsShellServer)
            {
                throw new SessionFailedException(
                    $"Connected to the app_process server ({ack.Message}) although the companion app was " +
                    $"expected. Start the capture service on the phone first.");
            }
        }

        var infoFrame = await Framing.ReadAsync(_stream!, timeout.Token).ConfigureAwait(false);
        if (infoFrame is null) return;

        if (infoFrame.Type == MessageType.DeviceInfo)
        {
            using (infoFrame)
            {
                DeviceInfo = DeviceInfoMessage.Decode(infoFrame.Payload.Span);
            }
            _log.Info("Session",
                $"Display {DeviceInfo.Width}x{DeviceInfo.Height} @ {DeviceInfo.DensityDpi}dpi, " +
                $"codec {DeviceInfo.Codec}, {DeviceInfo.BitrateBps / 1_000_000} Mbps, max {DeviceInfo.MaxFps} fps");
            DeviceInfoReceived?.Invoke(DeviceInfo);
        }
        else
        {
            using (infoFrame) RouteFrame(infoFrame);
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        long frames = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var frame = await Framing.ReadAsync(_stream!, ct).ConfigureAwait(false);
                if (frame is null)
                {
                    _log.Info("Session", "Server closed the stream.");
                    break;
                }

                if (frame.Type == MessageType.VideoPacket)
                {
                    frames++;
                    VideoFrames.Post(frame);
                    continue;
                }

                using (frame) RouteFrame(frame);
            }
        }
        catch (OperationCanceledException) { }
        catch (ProtocolException ex)
        {
            LastError = ex.Message;
            _log.Error("Session", $"Protocol error: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            if (!ct.IsCancellationRequested)
            {
                LastError = ex.Message;
                _log.Warn("Session", $"Stream closed: {ex.Message}");
            }
        }
        finally
        {
            _log.Info("Session", $"Reader stopped after {frames} video packets.");
            if (State == SessionState.Streaming && LastError is not null) State = SessionState.Failed;
            Closed?.Invoke(LastError ?? "Connection closed");
        }
    }

    private void RouteFrame(ProtocolFrame frame)
    {
        switch (frame.Type)
        {
            case MessageType.Log:
                {
                    var text = LogMessage.Decode(frame.Payload.Span).Text;
                    _log.Debug("Android", text);
                    RemoteLog?.Invoke(text);
                    break;
                }
            case MessageType.Stats:
                {
                    StatsReceived?.Invoke(StatsMessage.Decode(frame.Payload.Span));
                    break;
                }
            case MessageType.Error:
                {
                    var err = ErrorMessage.Decode(frame.Payload.Span);
                    LastError = err.Message;
                    _log.Error("Session", $"Device error {err.Code}: {err.Message}");
                    break;
                }
            case MessageType.DeviceInfo:
                {
                    DeviceInfo = DeviceInfoMessage.Decode(frame.Payload.Span);
                    DeviceInfoReceived?.Invoke(DeviceInfo);
                    break;
                }
        }
    }

    private async Task WriteLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var buffer in _outbound.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await Framing.WriteAsync(_stream!, buffer, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            if (!ct.IsCancellationRequested)
                _log.Warn("Session", $"Input channel closed: {ex.Message}");
        }
    }

    /// <summary>Queues a message for the phone without blocking the UI thread.</summary>
    public void Send(IProtocolMessage message)
    {
        if (State != SessionState.Streaming) return;
        if (!_outbound.Writer.TryWrite(Framing.Encode(message)))
            _log.Debug("Session", "Input queue rejected a message (session closing).");
    }

    public async Task LaunchAsync(AndroidApp app, CancellationToken ct = default)
    {
        if (Device is null) throw new InvalidOperationException("No device bound to this session.");
        _log.Info("Session", $"Launching {app.DisplayName} ({app.Package})");
        var result = await _link.LaunchAppAsync(Device.Serial, app.Package, app.HasExplicitActivity ? app.Activity : null, ct)
            .ConfigureAwait(false);
        if (!result.Success)
        {
            var text = result.CombinedOutput.Trim();
            _log.Error("Session", $"Launch failed: {text}");
            throw new SessionFailedException($"Could not launch {app.DisplayName}: {text}");
        }
        Send(new LogMessage($"Launched {app.Package}"));
    }

    public async Task StopAsync()
    {
        if (State == SessionState.Stopped) return;
        try { Send(new ControlMessage(ControlCommand.Shutdown)); } catch { /* best effort */ }
        await Task.Delay(150).ConfigureAwait(false);
        await CleanupAsync().ConfigureAwait(false);
        State = SessionState.Stopped;
    }

    private async Task CleanupAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        try { _outbound.Writer.TryComplete(); } catch { }
        if (_stream is not null) { try { _stream.Dispose(); } catch { } }
        if (_tcp is not null) { try { _tcp.Dispose(); } catch { } }

        try { if (_serverProcess is { HasExited: false }) _serverProcess.Kill(); }
        catch { /* adb may already be gone */ }
        _serverProcess?.Dispose();
        _serverProcess = null;

        foreach (var task in new[] { _readerTask, _writerTask, _serverLogTask })
        {
            if (task is null) continue;
            try { await task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* timeout or fault is fine during teardown */ }
        }
        _readerTask = _writerTask = _serverLogTask = null;

        if (Device is not null)
            await _link.RemoveForwardAsync(_localPort, Device.Serial).ConfigureAwait(false);

        VideoFrames.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        VideoFrames.Dispose();
        _cts.Dispose();
    }
}
