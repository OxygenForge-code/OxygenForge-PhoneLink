using System.Diagnostics;
using System.Text;
using PhoneLink.Adb;

namespace PhoneLink.Core;

/// <summary>A long-lived server process on the phone, as seen from the PC.</summary>
public interface IServerProcess : IDisposable
{
    TextReader StandardOutput { get; }
    TextReader StandardError { get; }
    bool HasExited { get; }
    int ExitCode { get; }
    void Kill();
}

/// <summary>
/// Everything a session needs from the phone transport. AdbClient is the real implementation;
/// tests substitute a simulated device so the full pipeline runs without hardware.
/// </summary>
public interface IDeviceLink
{
    Task ForwardAsync(int localPort, int remotePort, string serial, CancellationToken ct = default);
    Task RemoveForwardAsync(int localPort, string serial, CancellationToken ct = default);
    Task PushAsync(string serial, string localPath, string remotePath, CancellationToken ct = default);
    Task<AdbResult> ShellAsync(string serial, IEnumerable<string> shellArgs, CancellationToken ct = default);
    Task<AdbResult> LaunchAppAsync(string serial, string package, string? activity, CancellationToken ct = default);
    IServerProcess StartServer(string serial, string command);
}

/// <summary>Adapts the real adb command line client to <see cref="IDeviceLink"/>.</summary>
public sealed class AdbDeviceLink(AdbClient adb) : IDeviceLink
{
    public Task ForwardAsync(int localPort, int remotePort, string serial, CancellationToken ct = default) =>
        adb.ForwardAsync(localPort, remotePort, serial, ct);

    public Task RemoveForwardAsync(int localPort, string serial, CancellationToken ct = default) =>
        adb.RemoveForwardAsync(localPort, serial, ct);

    public Task PushAsync(string serial, string localPath, string remotePath, CancellationToken ct = default) =>
        adb.PushAsync(serial, localPath, remotePath, ct);

    public Task<AdbResult> ShellAsync(string serial, IEnumerable<string> shellArgs, CancellationToken ct = default) =>
        adb.ShellAsync(serial, shellArgs, null, ct);

    public Task<AdbResult> LaunchAppAsync(string serial, string package, string? activity, CancellationToken ct = default) =>
        adb.LaunchAppAsync(serial, package, activity, ct);

    public IServerProcess StartServer(string serial, string command) =>
        new ProcessServer(adb.StartShell(serial, [command]));

    private sealed class ProcessServer(Process process) : IServerProcess
    {
        public TextReader StandardOutput => process.StandardOutput;
        public TextReader StandardError => process.StandardError;
        public bool HasExited => process.HasExited;
        public int ExitCode => process.ExitCode;

        public void Kill()
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { /* the adb process may already be gone */ }
        }

        public void Dispose() => process.Dispose();
    }
}
