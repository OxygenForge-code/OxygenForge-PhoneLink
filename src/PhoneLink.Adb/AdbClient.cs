using System.Diagnostics;
using System.Text;

namespace PhoneLink.Adb;

public sealed record AdbResult(int ExitCode, string StandardOutput, string StandardError)
{
    public bool Success => ExitCode == 0;
    public string CombinedOutput => string.IsNullOrEmpty(StandardError) ? StandardOutput : $"{StandardOutput}\n{StandardError}";
}

public sealed class AdbException : Exception
{
    public AdbException(string message, AdbResult? result = null) : base(message) => Result = result;
    public AdbResult? Result { get; }
}

/// <summary>Thin, async wrapper over the adb command line client.</summary>
public sealed class AdbClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public AdbClient(string adbPath)
    {
        AdbPath = adbPath ?? throw new ArgumentNullException(nameof(adbPath));
    }

    public string AdbPath { get; }

    public static AdbClient? Create(string? explicitPath = null)
    {
        var path = AdbLocator.Locate(explicitPath);
        return path is null ? null : new AdbClient(path);
    }

    public async Task<AdbResult> RunAsync(IEnumerable<string> args, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            throw new AdbException($"Failed to start adb at '{AdbPath}': {ex.Message}");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout ?? DefaultTimeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            TryKill(process);
            throw new AdbException($"adb {string.Join(' ', args)} timed out after {(timeout ?? DefaultTimeout).TotalSeconds:0}s.");
        }

        // Ensure async readers flushed.
        process.WaitForExit();
        return new AdbResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private static void TryKill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* best effort */ }
    }

    /// <summary>Starts a long-lived <c>adb -s SERIAL shell ...</c> with streamed stdout/stderr.</summary>
    public Process StartShell(string serial, IEnumerable<string> shellCommand)
    {
        var psi = new ProcessStartInfo
        {
            FileName = AdbPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("shell");
        foreach (var arg in shellCommand) psi.ArgumentList.Add(arg);

        var process = new Process { StartInfo = psi };
        process.Start();
        return process;
    }

    public Task<AdbResult> VersionAsync(CancellationToken ct = default) => RunAsync(["version"], ct: ct);

    public async Task EnsureServerAsync(CancellationToken ct = default)
    {
        await RunAsync(["start-server"], ct: ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AdbDeviceEntry>> GetDevicesAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(["devices", "-l"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParseDevices(result.StandardOutput);
    }

    /// <summary>
    /// Reads system properties. `getprop` takes a single name, so asking for five keys at once
    /// returns one value and silently leaves the rest empty; one dump covers them all.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> GetPropsAsync(string serial, IReadOnlyList<string> keys, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", serial, "shell", "getprop"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParseGetPropDump(result.StandardOutput, keys);
    }

    public async Task<int?> GetBatteryLevelAsync(string serial, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", serial, "shell", "dumpsys", "battery"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParseBatteryLevel(result.StandardOutput);
    }

    public async Task<(int Width, int Height)?> GetDisplaySizeAsync(string serial, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", serial, "shell", "wm", "size"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParseWmSize(result.StandardOutput);
    }

    public async Task<int?> GetDensityAsync(string serial, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", serial, "shell", "wm", "density"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParseWmDensity(result.StandardOutput);
    }

    public async Task<int> GetRotationAsync(string serial, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", serial, "shell", "dumpsys", "window", "displays"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParseRotationDegrees(result.StandardOutput);
    }

    /// <summary>Launchable "pkg/activity" components. Falls back to package list on older Android.</summary>
    public async Task<IReadOnlyList<string>> GetLaunchableComponentsAsync(string serial, CancellationToken ct = default)
    {
        var result = await RunAsync(
            ["-s", serial, "shell", "cmd", "package", "query-activities", "--brief",
             "-a", "android.intent.action.MAIN", "-c", "android.intent.category.LAUNCHER"], ct: ct).ConfigureAwait(false);
        var components = AdbOutputParser.ParseLaunchableComponents(result.StandardOutput);
        if (components.Count > 0) return components;

        var packages = await RunAsync(["-s", serial, "shell", "pm", "list", "packages", "-3"], ct: ct).ConfigureAwait(false);
        return AdbOutputParser.ParsePackageList(packages.StandardOutput)
            .Select(p => $"{p}/")
            .ToList();
    }

    public async Task<AdbResult> LaunchAppAsync(string serial, string package, string? activity = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(activity))
        {
            return await RunAsync(["-s", serial, "shell", "am", "start", "-n", $"{package}/{activity}"], ct: ct).ConfigureAwait(false);
        }

        // Monkey resolves the default launcher activity without needing a package manager query per app.
        return await RunAsync(
            ["-s", serial, "shell", "monkey", "-p", package, "-c", "android.intent.category.LAUNCHER", "1"], ct: ct).ConfigureAwait(false);
    }

    public Task<AdbResult> ForceStopAsync(string serial, string package, CancellationToken ct = default) =>
        RunAsync(["-s", serial, "shell", "am", "force-stop", package], ct: ct);

    public async Task ForwardAsync(int localPort, int remotePort, string? serial = null, CancellationToken ct = default)
    {
        var args = new List<string>();
        if (serial is not null) { args.Add("-s"); args.Add(serial); }
        args.AddRange(["forward", $"tcp:{localPort}", $"tcp:{remotePort}"]);
        var result = await RunAsync(args, ct: ct).ConfigureAwait(false);
        if (!result.Success)
            throw new AdbException($"adb forward tcp:{localPort} tcp:{remotePort} failed: {result.CombinedOutput.Trim()}", result);
    }

    public async Task RemoveForwardAsync(int localPort, string? serial = null, CancellationToken ct = default)
    {
        var args = new List<string>();
        if (serial is not null) { args.Add("-s"); args.Add(serial); }
        args.AddRange(["forward", "--remove", $"tcp:{localPort}"]);
        await RunAsync(args, ct: ct).ConfigureAwait(false);
    }

    public async Task PushAsync(string serial, string localPath, string remotePath, CancellationToken ct = default)
    {
        var result = await RunAsync(["-s", serial, "push", localPath, remotePath], TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
        if (!result.Success)
            throw new AdbException($"adb push {localPath} -> {remotePath} failed: {result.CombinedOutput.Trim()}", result);
    }

    public Task<AdbResult> ShellAsync(string serial, IEnumerable<string> shellArgs, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var args = new List<string> { "-s", serial, "shell" };
        args.AddRange(shellArgs);
        return RunAsync(args, timeout, ct);
    }

    public Task<AdbResult> GetModelAsync(string serial, CancellationToken ct = default) =>
        RunAsync(["-s", serial, "shell", "getprop", "ro.product.model"], ct: ct);
}
