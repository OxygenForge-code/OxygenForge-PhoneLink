using PhoneLink.Adb;

namespace PhoneLink.Core;

public enum ConnectionTransport { Usb, TcpIp, Unknown }

/// <summary>Everything the UI needs to describe one connected phone.</summary>
public sealed record ConnectedDevice(
    string Serial,
    string Model,
    string Manufacturer,
    string AndroidRelease,
    int SdkInt,
    int? BatteryPercent,
    ConnectionTransport Transport,
    string AdbState,
    int ScreenWidth,
    int ScreenHeight,
    int DensityDpi,
    int RotationDegrees)
{
    public bool IsOnline => AdbState == "device";
    public string TransportLabel => Transport switch
    {
        ConnectionTransport.Usb => "USB",
        ConnectionTransport.TcpIp => "Wi-Fi (ADB over TCP)",
        _ => "Unknown",
    };
    public string DisplayName => string.IsNullOrWhiteSpace(Model) ? Serial : Model;
}

/// <summary>Polls adb for device state and raises change notifications.</summary>
public sealed class DeviceMonitor : IAsyncDisposable
{
    private readonly AdbClient _adb;
    private readonly IPhoneLinkLogger _log;
    private readonly TimeSpan _pollInterval;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private ConnectedDevice? _current;

    public DeviceMonitor(AdbClient adb, IPhoneLinkLogger log, TimeSpan? pollInterval = null)
    {
        _adb = adb;
        _log = new ScopedLogger(log, "Device");
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(2);
    }

    public ConnectedDevice? Current => _current;

    public event Action<ConnectedDevice>? DeviceConnected;
    public event Action<ConnectedDevice>? DeviceUpdated;
    public event Action<string>? DeviceDisconnected;

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await ScanOnceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.Warn("Device", $"Poll failed: {ex.Message}");
            }

            try { await Task.Delay(_pollInterval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>One scan cycle: refresh the device list and enrich the active device.</summary>
    public async Task<ConnectedDevice?> ScanOnceAsync(CancellationToken ct = default)
    {
        IReadOnlyList<AdbDeviceEntry> entries;
        try
        {
            entries = await _adb.GetDevicesAsync(ct).ConfigureAwait(false);
        }
        catch (AdbException ex)
        {
            _log.Warn("Device", $"adb devices failed: {ex.Message}");
            return _current;
        }

        var usable = entries.FirstOrDefault(e => e.IsUsable);
        if (usable is null)
        {
            if (_current is not null)
            {
                var lostSerial = _current.Serial;
                _current = null;
                _log.Info("Device", $"Device disconnected: {lostSerial}");
                DeviceDisconnected?.Invoke(lostSerial);
            }
            else
            {
                var unauthorized = entries.FirstOrDefault(e => e.State == "unauthorized");
                if (unauthorized is not null && _lastUnauthorizedSerial != unauthorized.Serial)
                {
                    _lastUnauthorizedSerial = unauthorized.Serial;
                    _log.Warn("Device", "Device is unauthorized. Accept the 'Allow USB debugging' prompt on the phone.");
                }
                var offline = entries.FirstOrDefault(e => e.State == "offline");
                if (offline is not null && _lastOfflineSerial != offline.Serial)
                {
                    _lastOfflineSerial = offline.Serial;
                    _log.Warn("Device", "Device is offline. Try reconnecting the USB cable or 'adb kill-server'.");
                }
            }
            return _current;
        }

        var device = await DescribeAsync(usable, ct).ConfigureAwait(false);
        bool isNew = _current is null;
        var previous = _current;
        _current = device;

        if (isNew)
        {
            _log.Info("Device", $"ADB device detected: {device.Serial}");
            _log.Info("Device", $"Device: {device.Model} ({device.Manufacturer})");
            _log.Info("Device", $"Android version: {device.AndroidRelease} (API {device.SdkInt})");
            _log.Info("Device", $"Battery: {(device.BatteryPercent?.ToString() ?? "?")}%  Transport: {device.TransportLabel}");
            DeviceConnected?.Invoke(device);
        }
        else if (previous != device)
        {
            DeviceUpdated?.Invoke(device);
        }
        return device;
    }

    private string? _lastUnauthorizedSerial;
    private string? _lastOfflineSerial;

    private static readonly string[] PropKeys =
    [
        "ro.product.model", "ro.product.manufacturer", "ro.build.version.release",
        "ro.build.version.sdk", "ro.product.device",
    ];

    private async Task<ConnectedDevice> DescribeAsync(AdbDeviceEntry entry, CancellationToken ct)
    {
        var props = await _adb.GetPropsAsync(entry.Serial, PropKeys, ct).ConfigureAwait(false);
        int? battery = await _adb.GetBatteryLevelAsync(entry.Serial, ct).ConfigureAwait(false);
        var size = await _adb.GetDisplaySizeAsync(entry.Serial, ct).ConfigureAwait(false);
        int? density = await _adb.GetDensityAsync(entry.Serial, ct).ConfigureAwait(false);

        string model = props.GetValueOrDefault("ro.product.model", entry.Model ?? entry.Serial);
        string manufacturer = props.GetValueOrDefault("ro.product.manufacturer", "");
        string release = props.GetValueOrDefault("ro.build.version.release", "?");
        _ = int.TryParse(props.GetValueOrDefault("ro.build.version.sdk", "0"), out int sdk);

        var transport = entry.Serial.Contains(':') ? ConnectionTransport.TcpIp : ConnectionTransport.Usb;

        return new ConnectedDevice(
            entry.Serial,
            model,
            manufacturer,
            release,
            sdk,
            battery,
            transport,
            entry.State,
            size?.Width ?? 0,
            size?.Height ?? 0,
            density ?? 0,
            0);
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);
            try { if (_loop is not null) await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            _cts.Dispose();
            _cts = null;
            _loop = null;
        }
    }
}
