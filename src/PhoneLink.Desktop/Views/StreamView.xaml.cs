using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PhoneLink.Core;
using PhoneLink.Protocol;

namespace PhoneLink.Desktop.Views;

/// <summary>
/// The interactive phone surface: renders decoded frames and forwards mouse/keyboard input.
/// Android applications keep running on the phone; this control is only presentation + control.
/// </summary>
public partial class StreamView : UserControl
{
    private RemoteDisplayController? _controller;

    public StreamView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateStats();
    }

    public void Attach(RemoteDisplayController controller)
    {
        Detach();
        _controller = controller;
        _controller.FrameRendered += OnFrameRendered;
        Placeholder.Visibility = Visibility.Collapsed;
        UpdateStats();
    }

    public void Detach()
    {
        if (_controller is not null) _controller.FrameRendered -= OnFrameRendered;
        _controller = null;
        Surface.Source = null;
        Placeholder.Visibility = Visibility.Visible;
        PlaceholderDetail.Text = string.Empty;
        UpdateStats();
    }

    public void ShowError(string message)
    {
        PlaceholderDetail.Text = message;
        Placeholder.Visibility = Visibility.Visible;
    }

    private void OnFrameRendered()
    {
        if (_controller is null) return;
        Surface.Source = _controller.ImageSource;
        UpdateStats();
    }

    private void UpdateStats()
    {
        if (_controller is null)
        {
            StatsText.Text = string.Empty;
            return;
        }
        var (frameW, frameH) = _controller.FrameSize;
        var (devW, devH) = _controller.DeviceSize;
        StatsText.Text = frameW > 0
            ? $"{frameW}×{frameH} · {_controller.RenderedFrames} frames · device {devW}×{devH}"
            : "waiting for the first frame…";
    }

    /// <summary>Maps a point in this control onto phone pixels; false when in the letterbox.</summary>
    private bool TryMap(Point point, out int deviceX, out int deviceY)
    {
        deviceX = deviceY = 0;
        if (_controller is null) return false;
        var (devW, devH) = _controller.DeviceSize;
        if (devW <= 0 || devH <= 0) return false;

        var geometry = new StreamGeometry(
            (int)Math.Round(Surface.ActualWidth),
            (int)Math.Round(Surface.ActualHeight),
            devW, devH);
        return geometry.TryMapToDevice(point.X, point.Y, out deviceX, out deviceY);
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        if (!TryMap(e.GetPosition(Surface), out int x, out int y)) return;
        CaptureMouse();
        _controller?.PointerDown(x, y);
        e.Handled = true;
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!TryMap(e.GetPosition(Surface), out int x, out int y)) x = y = 0;
        ReleaseMouseCapture();
        _controller?.PointerUp(x, y);
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!TryMap(e.GetPosition(Surface), out int x, out int y)) return;
        _controller?.PointerMoved(x, y);
    }

    private void OnMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        _controller?.SendControl(ControlCommand.Back);
        e.Handled = true;
    }

    /// <summary>WPF raises MouseDown only for buttons without a dedicated event (middle, X1/X2).</summary>
    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle) return;
        Focus();
        _controller?.SendControl(ControlCommand.Home);
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!TryMap(e.GetPosition(Surface), out int x, out int y)) return;
        // A wheel notch is 120 units; Android scrolls content with a positive vScroll.
        _controller?.Scroll(x, y, 0, -e.Delta / 120.0);
        e.Handled = true;
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (IsMouseCaptured) return;
        _controller?.PointerCancelled();
    }

    private void OnLostFocus(object sender, RoutedEventArgs e) => _controller?.PointerCancelled();

    private static bool IsModifier(Key key) => key
        is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl
        or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System;

    /// <summary>Keys forwarded as key events; everything else arrives as text input.</summary>
    private static readonly HashSet<Key> KeyEventKeys = new()
    {
        Key.Tab, Key.Enter, Key.Back, Key.Escape, Key.Delete, Key.Insert,
        Key.Up, Key.Down, Key.Left, Key.Right, Key.Home, Key.End, Key.PageUp, Key.PageDown,
        Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6, Key.F7, Key.F8, Key.F9, Key.F10, Key.F11, Key.F12,
        Key.VolumeUp, Key.VolumeDown, Key.VolumeMute, Key.MediaPlayPause, Key.MediaNextTrack, Key.MediaPreviousTrack,
    };

    private (bool Shift, bool Ctrl, bool Alt) Modifiers() => (
        (Keyboard.Modifiers & ModifierKeys.Shift) != 0,
        (Keyboard.Modifiers & ModifierKeys.Control) != 0,
        (Keyboard.Modifiers & ModifierKeys.Alt) != 0);

    /// <summary>Ctrl/Alt + letter or digit is a shortcut, not text, so it needs key events.</summary>
    private static bool IsShortcutKey(Key key) =>
        (key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9);

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_controller is null) return;

        var (shift, ctrl, alt) = Modifiers();
        bool shortcut = (ctrl || alt) && IsShortcutKey(e.Key);
        if (!IsModifier(e.Key) && !KeyEventKeys.Contains(e.Key) && !shortcut) return;
        _controller.SendKey(KeyInterop.VirtualKeyFromKey(e.Key), isDown: true, shift, ctrl, alt);
        e.Handled = true;
    }

    private void OnPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_controller is null) return;

        var (shift, ctrl, alt) = Modifiers();
        bool shortcut = (ctrl || alt) && IsShortcutKey(e.Key);
        if (!IsModifier(e.Key) && !KeyEventKeys.Contains(e.Key) && !shortcut) return;
        _controller.SendKey(KeyInterop.VirtualKeyFromKey(e.Key), isDown: false, shift, ctrl, alt);
        e.Handled = true;
    }

    /// <summary>
    /// Printable characters are sent as text so the Android IME and keyboard layout decide how
    /// they land; this also covers characters that need a different layout than the PC's.
    /// </summary>
    private void OnPreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        if (_controller is null || string.IsNullOrEmpty(e.Text)) return;
        _controller.SendText(e.Text);
        e.Handled = true;
    }
}
