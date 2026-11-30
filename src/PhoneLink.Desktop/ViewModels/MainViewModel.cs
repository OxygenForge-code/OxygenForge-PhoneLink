using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using PhoneLink.Adb;
using PhoneLink.Core;
using PhoneLink.Protocol;

namespace PhoneLink.Desktop.ViewModels;

/// <summary>
/// Application state and commands for the main window: device discovery, the app launcher,
/// session lifecycle, live statistics and the debug console.
/// </summary>
public sealed class MainViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly PhoneLinkLogger _logger;
    private readonly Dispatcher _dispatcher;
    private readonly PhoneLinkSettings _settings;
    private readonly List<AndroidApp> _allApps = new();

    private AdbClient? _adb;
    private DeviceMonitor? _monitor;
    private PhoneLinkSession? _session;
    private ConnectedDevice? _selectedDevice;
    private AndroidApp? _selectedApp;
    private string _appSearch = string.Empty;
    private string _status = "Starting…";
    private string _windowsRuntimeName = "Wine + Box64";
    private string _windowsRuntimeNote = "";
    private string _windowsAppsSummary = "loading…";
    private string _adbStatus = "Detecting adb…";
    private bool _isConnected;
    private bool _isStreaming;
    private int _fps;
    private int _latencyMs;
    private string _streamInfo = "No device selected";

    public MainViewModel()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _settings = PhoneLinkSettings.Load();
        Directory.CreateDirectory(_settings.LogDirectory);
        var logFile = Path.Combine(_settings.LogDirectory, $"phonelink-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        _logger = new PhoneLinkLogger(logFile);
        _logger.EntryWritten += entry => Ui(() => AppendLog(entry.ToString()));
        UiDiagnostics.Message += message => Ui(() => AppendLog($"[UI] {message}"));
        foreach (var pending in UiDiagnostics.Snapshot()) AppendLog($"[UI] {pending}");

        RefreshDevicesCommand = new AsyncRelayCommand(RefreshDevicesAsync);
        LoadAppsCommand = new AsyncRelayCommand(LoadAppsAsync, () => SelectedDevice is not null);
        LaunchAppCommand = new AsyncRelayCommand(LaunchSelectedAppAsync, () => SelectedApp is not null && IsStreaming);
        StartSessionCommand = new AsyncRelayCommand(StartSessionAsync, () => SelectedDevice is not null && !IsStreaming);
        StopSessionCommand = new AsyncRelayCommand(StopSessionAsync, () => IsStreaming);
        ClearLogsCommand = new RelayCommand(() => Logs.Clear());
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        KeyFrameCommand = new RelayCommand(() => Session?.Send(new ControlMessage(ControlCommand.RequestKeyFrame)), () => IsStreaming);
        BackCommand = new RelayCommand(() => Session?.Send(new ControlMessage(ControlCommand.Back)), () => IsStreaming);
        HomeCommand = new RelayCommand(() => Session?.Send(new ControlMessage(ControlCommand.Home)), () => IsStreaming);
        AppSwitchCommand = new RelayCommand(() => Session?.Send(new ControlMessage(ControlCommand.AppSwitch)), () => IsStreaming);

        _ = InitializeAsync();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ConnectedDevice> Devices { get; } = new();
    public ObservableCollection<AndroidApp> Apps { get; } = new();
    public ObservableCollection<WindowsAppRow> WindowsApps { get; } = new();
    public ObservableCollection<string> Logs { get; } = new();
    public ObservableCollection<string> DeviceDetails { get; } = new();

    public PhoneLinkSettings Settings => _settings;
    public PhoneLinkSession? Session => _session;
    public IPhoneLinkLogger Logger => _logger;

    public ICommand RefreshDevicesCommand { get; }
    public ICommand LoadAppsCommand { get; }
    public ICommand LaunchAppCommand { get; }
    public ICommand StartSessionCommand { get; }
    public ICommand StopSessionCommand { get; }
    public ICommand ClearLogsCommand { get; }
    public ICommand OpenLogFolderCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand KeyFrameCommand { get; }
    public ICommand BackCommand { get; }
    public ICommand HomeCommand { get; }
    public ICommand AppSwitchCommand { get; }

    public ConnectedDevice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetField(ref _selectedDevice, value)) return;
            UpdateDeviceDetails();
            (LoadAppsCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (StartSessionCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public AndroidApp? SelectedApp
    {
        get => _selectedApp;
        set
        {
            if (!SetField(ref _selectedApp, value)) return;
            (LaunchAppCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    public string AppSearch
    {
        get => _appSearch;
        set
        {
            if (!SetField(ref _appSearch, value)) return;
            ApplyAppFilter();
        }
    }

    public string Status { get => _status; private set => SetField(ref _status, value); }

    public string WindowsRuntimeName { get => _windowsRuntimeName; private set => SetField(ref _windowsRuntimeName, value); }
    public string WindowsRuntimeNote { get => _windowsRuntimeNote; private set => SetField(ref _windowsRuntimeNote, value); }
    public string WindowsAppsSummary { get => _windowsAppsSummary; private set => SetField(ref _windowsAppsSummary, value); }
    public string AdbStatus { get => _adbStatus; private set => SetField(ref _adbStatus, value); }
    public bool IsConnected { get => _isConnected; private set => SetField(ref _isConnected, value); }
    public bool IsStreaming { get => _isStreaming; private set => SetField(ref _isStreaming, value); }
    public int Fps { get => _fps; private set => SetField(ref _fps, value); }
    public int LatencyMs { get => _latencyMs; private set => SetField(ref _latencyMs, value); }
    public string StreamInfo { get => _streamInfo; private set => SetField(ref _streamInfo, value); }

    public string ConnectionLabel => SelectedDevice is null ? "No device" : SelectedDevice.TransportLabel;

    /// <summary>
    /// Marshals a callback to the UI thread. A failure is written straight to the diagnostics file
    /// and never back into the logger: logging here would raise EntryWritten, which appends another
    /// entry, which fails again — the dispatcher would never drain and the window would stop
    /// responding without a single line appearing on screen.
    /// </summary>
    private void Ui(Action action) => _dispatcher.BeginInvoke(() =>
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            UiDiagnostics.Write("UI handler failed: " + ex);
            // Visible, but bounded: a failing handler that logged on every failure would feed itself
            // and freeze the dispatcher, which is exactly the bug this replaced.
            if (Interlocked.Increment(ref _uiFailures) <= 5) _logger.Error("UI", ex.Message);
        }
    });

    private int _uiFailures;

    private void LogEnvironment()
    {
        _logger.Info("App", $"OxygenForge PhoneLink {AppInfo.Version} starting");
        _logger.Info("App", $"OS: {Environment.OSVersion} | .NET {Environment.Version} | {(Environment.Is64BitProcess ? "x64" : "x86")}");
        _logger.Info("App", $"Culture: {CultureInfo.CurrentCulture.Name} | UI language pinned to '{AppInfo.LanguageTag}'");

        try
        {
            _logger.Info("App", $"Globalization: {CultureInfo.GetCultureInfo("en-US").EnglishName} (ICU available)");
        }
        catch (Exception ex)
        {
            _logger.Error("App", $"Globalization is unavailable ({ex.GetType().Name}): {ex.Message}");
        }
    }

    private void LoadWindowsAppCatalog()
    {
        try
        {
            var catalog = WindowsAppCatalog.Load();
            WindowsRuntimeName = catalog.RuntimeName;
            WindowsRuntimeNote = catalog.RuntimeNote;
            foreach (var app in catalog.Apps) WindowsApps.Add(new WindowsAppRow(app));
            WindowsAppsSummary = $"{WindowsApps.Count(a => a.IsSupported)} supported of {WindowsApps.Count} listed";
        }
        catch (Exception ex)
        {
            WindowsAppsSummary = "catalog unavailable: " + ex.Message;
        }
    }

    private async Task InitializeAsync()
    {
        LoadWindowsAppCatalog();
        LogEnvironment();
        var adbPath = AdbLocator.Locate(_settings.AdbPath);
        if (adbPath is null)
        {
            AdbStatus = "adb not found";
            Status = "Install Android platform-tools, then press Refresh.";
            _logger.Error("Adb", "adb was not found in the Android SDK folders or on PATH. " +
                                 "Install it with scripts/install-prerequisites.ps1 or set the adb path in Settings.");
            return;
        }

        _adb = new AdbClient(adbPath);
        AdbStatus = $"adb: {adbPath}";
        _logger.Info("Adb", $"Using adb at {adbPath}");

        try
        {
            var version = await _adb.VersionAsync();
            _logger.Info("Adb", version.StandardOutput.Trim().Replace("\n", " "));
        }
        catch (AdbException ex)
        {
            _logger.Warn("Adb", ex.Message);
        }

        _monitor = new DeviceMonitor(_adb, _logger, TimeSpan.FromSeconds(2));
        _monitor.DeviceConnected += device => Ui(() => OnDeviceConnected(device));
        _monitor.DeviceUpdated += device => Ui(() => OnDeviceUpdated(device));
        _monitor.DeviceDisconnected += serial => Ui(() => OnDeviceDisconnected(serial));
        _monitor.Start();

        await RefreshDevicesAsync();
    }

    private async Task RefreshDevicesAsync()
    {
        if (_adb is null) return;
        try
        {
            var entries = await _adb.GetDevicesAsync();
            var usable = entries.Where(e => e.IsUsable).ToList();
            Status = usable.Count == 0
                ? "No device detected. Enable USB debugging and connect the phone."
                : $"{usable.Count} device(s) connected";

            foreach (var entry in usable)
            {
                if (Devices.Any(d => d.Serial == entry.Serial)) continue;
                if (_monitor is not null) await _monitor.ScanOnceAsync();
            }

            if (usable.Count == 0)
            {
                var unauthorized = entries.FirstOrDefault(e => e.State == "unauthorized");
                if (unauthorized is not null)
                    Status = "Device unauthorized — accept the USB debugging prompt on the phone.";
            }
        }
        catch (AdbException ex)
        {
            Status = ex.Message;
            _logger.Error("Adb", ex.Message);
        }
    }

    private void OnDeviceConnected(ConnectedDevice device)
    {
        if (Devices.All(d => d.Serial != device.Serial)) Devices.Add(device);
        SelectedDevice = device;
        IsConnected = true;
        Status = $"Connected to {device.DisplayName}";
    }

    private void OnDeviceUpdated(ConnectedDevice device)
    {
        int index = Devices.ToList().FindIndex(d => d.Serial == device.Serial);
        if (index >= 0) Devices[index] = device;
        if (SelectedDevice?.Serial == device.Serial) SelectedDevice = device;
    }

    private void OnDeviceDisconnected(string serial)
    {
        var existing = Devices.FirstOrDefault(d => d.Serial == serial);
        if (existing is not null) Devices.Remove(existing);
        if (SelectedDevice?.Serial == serial)
        {
            SelectedDevice = null;
            IsConnected = false;
            Status = "Device disconnected";
            DeviceDetails.Clear();
        }
    }

    private void UpdateDeviceDetails()
    {
        DeviceDetails.Clear();
        if (SelectedDevice is null) return;
        var d = SelectedDevice;
        DeviceDetails.Add($"Model: {d.Model}");
        DeviceDetails.Add($"Manufacturer: {d.Manufacturer}");
        DeviceDetails.Add($"Android: {d.AndroidRelease} (API {d.SdkInt})");
        DeviceDetails.Add($"Resolution: {d.ScreenWidth}×{d.ScreenHeight} @ {d.DensityDpi} dpi");
        DeviceDetails.Add($"Battery: {d.BatteryPercent?.ToString() ?? "unknown"}%");
        DeviceDetails.Add($"Transport: {d.TransportLabel}");
        DeviceDetails.Add($"ADB state: {d.AdbState}");
        DeviceDetails.Add($"Serial: {d.Serial}");
        OnPropertyChanged(nameof(ConnectionLabel));
    }

    private async Task LoadAppsAsync()
    {
        if (_adb is null || SelectedDevice is null) return;
        try
        {
            Status = "Loading installed applications…";
            var components = await _adb.GetLaunchableComponentsAsync(SelectedDevice.Serial);
            _allApps.Clear();
            _allApps.AddRange(AppCatalog.FromComponents(components));
            ApplyAppFilter();
            Status = $"{_allApps.Count} launchable applications";
            _logger.Info("Apps", $"Discovered {_allApps.Count} launchable activities");
        }
        catch (AdbException ex)
        {
            Status = $"Could not list applications: {ex.Message}";
            _logger.Error("Apps", ex.Message);
        }
    }

    private void ApplyAppFilter()
    {
        Apps.Clear();
        foreach (var app in AppCatalog.Filter(_allApps, AppSearch)) Apps.Add(app);
    }

    private async Task StartSessionAsync()
    {
        if (_adb is null)
        {
            _logger.Error("Session", "Start stream needs adb, and adb was not found. Check Settings → adb path.");
            Status = "adb not found";
            return;
        }

        if (SelectedDevice is null)
        {
            _logger.Error("Session", "Start stream needs a device. Select one on the Devices tab first.");
            Status = "No device selected";
            return;
        }
        try
        {
            Status = "Starting stream…";
            _session = new PhoneLinkSession(new AdbDeviceLink(_adb), _logger, _settings);
            _session.StatsReceived += stats => Ui(() => ApplyStats(stats));
            _session.Closed += reason => Ui(() => OnSessionClosed(reason));
            await _session.StartAsync(SelectedDevice);
            IsStreaming = true;
            StreamInfo = _session.DeviceInfo is { } info
                ? $"{info.Width}×{info.Height} · {info.Codec} · max {info.MaxFps} fps"
                : "Streaming";
            Status = "Streaming";
            RaiseSessionCommands();
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            _logger.Error("Session", ex.Message);
            IsStreaming = false;
            RaiseSessionCommands();
        }
    }

    private void ApplyStats(StatsMessage stats)
    {
        Fps = stats.Fps;
        LatencyMs = stats.EncodeTimeUs / 1000;
    }

    private void OnSessionClosed(string reason)
    {
        IsStreaming = false;
        Fps = 0;
        Status = $"Stream ended: {reason}";
        RaiseSessionCommands();
    }

    private async Task StopSessionAsync()
    {
        if (_session is null) return;
        await _session.StopAsync();
        await _session.DisposeAsync();
        _session = null;
        IsStreaming = false;
        Fps = 0;
        Status = "Stopped";
        RaiseSessionCommands();
    }

    private async Task LaunchSelectedAppAsync()
    {
        if (_session is null || SelectedApp is null) return;
        try
        {
            await _session.LaunchAsync(SelectedApp);
            Status = $"Launched {SelectedApp.DisplayName} on the phone";
            StreamInfo = $"{SelectedApp.DisplayName} · live from the phone";
        }
        catch (Exception ex)
        {
            Status = ex.Message;
            _logger.Error("Launch", ex.Message);
        }
    }

    private void RaiseSessionCommands()
    {
        foreach (var command in new[] { StartSessionCommand, StopSessionCommand, LaunchAppCommand, KeyFrameCommand, BackCommand, HomeCommand, AppSwitchCommand })
        {
            (command as AsyncRelayCommand)?.RaiseCanExecuteChanged();
            (command as RelayCommand)?.RaiseCanExecuteChanged();
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save();
            _logger.Info("Settings", "Saved");
            Status = "Settings saved";
        }
        catch (Exception ex)
        {
            Status = $"Could not save settings: {ex.Message}";
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(_settings.LogDirectory);
            Process.Start(new ProcessStartInfo { FileName = _settings.LogDirectory, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.Warn("Logs", ex.Message);
        }
    }

    private void AppendLog(string line)
    {
        Logs.Add(line);
        while (Logs.Count > 2000) Logs.RemoveAt(0);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        if (_monitor is not null) await _monitor.DisposeAsync();
        _logger.Dispose();
    }
}
