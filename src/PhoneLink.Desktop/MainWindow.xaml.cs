using System.ComponentModel;
using System.Windows;
using PhoneLink.Core;
using PhoneLink.Desktop.ViewModels;
using PhoneLink.Desktop.Views;

namespace PhoneLink.Desktop;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private RemoteDisplayController? _display;

    public MainWindow()
    {
        InitializeComponent();
        Title = $"OxygenForge PhoneLink v{AppInfo.Version}";
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Logs.CollectionChanged += (_, _) =>
        {
            // ScrollIntoView on a ListBox that is not on screen can throw, and a throw inside this
            // handler used to feed itself through the logger. Only follow the tail when visible.
            if (!LogsTab.IsSelected || _viewModel.Logs.Count == 0) return;
            var last = _viewModel.Logs[^1];
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                try { LogList.ScrollIntoView(last); } catch { /* not realised yet; next entry will retry */ }
            }));
        };
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsStreaming)) return;

        if (_viewModel.IsStreaming && _viewModel.Session is not null)
        {
            AttachDisplay(_viewModel.Session);
        }
        else
        {
            DetachDisplay();
        }
    }

    private void AttachDisplay(PhoneLinkSession session)
    {
        DetachDisplay();
        try
        {
            _display = new RemoteDisplayController(session, Dispatcher, message => _viewModel.Logger.Info("Video", message))
            {
                HoverEnabled = _viewModel.Settings.ForwardHover,
                ScrollSensitivity = _viewModel.Settings.ScrollSensitivity,
            };
            _display.Start();
            Stream.Attach(_display);
            _viewModel.Logger.Info("Video", "Decoder started; waiting for the first frame.");
        }
        catch (Exception ex)
        {
            _viewModel.Logger.Error("Video", $"Could not start the decoder: {ex.Message}");
            Stream.ShowError($"Video decoder unavailable: {ex.Message}");
        }
    }

    private void DetachDisplay()
    {
        if (_display is null) return;
        Stream.Detach();
        _display.Dispose();
        _display = null;
    }

    protected override async void OnClosed(EventArgs e)
    {
        DetachDisplay();
        await _viewModel.DisposeAsync();
        base.OnClosed(e);
    }
}
