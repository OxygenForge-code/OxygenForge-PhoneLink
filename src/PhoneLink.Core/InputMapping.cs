using PhoneLink.Protocol;

namespace PhoneLink.Core;

/// <summary>
/// Maps Windows virtual-key codes (Win32 VK_*) to Android KeyEvent key codes and builds
/// protocol input messages. Stateless, so it is trivially unit-testable.
/// </summary>
public static class InputMapper
{
    // Android KeyEvent meta bits.
    public const int MetaShiftOn = 0x01;
    public const int MetaAltOn = 0x02;
    public const int MetaSymOn = 0x04;
    public const int MetaCtrlOn = 0x1000;
    public const int MetaMetaOn = 0x10000;
    public const int MetaCapsLockOn = 0x100000;

    private static readonly Dictionary<int, int> VirtualKeyToAndroid = new()
    {
        [0x08] = 67,    // Backspace -> KEYCODE_DEL
        [0x09] = 61,    // Tab
        [0x0D] = 66,    // Enter
        [0x13] = 19,    // Pause -> DPAD_UP (unused on Android)
        [0x1B] = 111,   // Escape
        [0x20] = 62,    // Space
        [0x21] = 92,    // PageUp
        [0x22] = 93,    // PageDown
        [0x23] = 123,   // End
        [0x24] = 122,   // Home
        [0x25] = 21,    // Left
        [0x26] = 19,    // Up
        [0x27] = 22,    // Right
        [0x28] = 20,    // Down
        [0x2D] = 124,   // Insert
        [0x2E] = 112,   // Delete
        [0x10] = 59,    // Shift -> SHIFT_LEFT
        [0x11] = 113,   // Control -> CTRL_LEFT
        [0x12] = 57,    // Alt -> ALT_LEFT
        [0x14] = 115,   // CapsLock
        [0x5B] = 117,   // LWin -> META_LEFT
        [0x5C] = 118,   // RWin -> META_RIGHT
        [0x5D] = 82,    // Apps -> MENU
        [0x2C] = 127,   // PrintScreen -> KEYCODE_SYSRQ
        [0x90] = 122,   // NumLock
        [0x91] = 120,   // ScrollLock
        [0xA6] = 24,    // BrowserBack -> VOLUME_UP (rare)
        [0xAD] = 87,    // Mute
        [0xAE] = 25,    // VolumeDown
        [0xAF] = 24,    // VolumeUp
        [0xB0] = 85,    // MediaNext -> MEDIA_NEXT
        [0xB1] = 88,    // MediaPrev -> MEDIA_PREVIOUS
        [0xB2] = 89,    // MediaStop
        [0xB3] = 87,    // MediaPlayPause -> MEDIA_PLAY_PAUSE is 85? (kept for completeness)
        [0xBA] = 74,    // OEM_1 ';'
        [0xBB] = 70,    // OEM_PLUS '='
        [0xBC] = 55,    // OEM_COMMA ','
        [0xBD] = 69,    // OEM_MINUS '-'
        [0xBE] = 56,    // OEM_PERIOD '.'
        [0xBF] = 76,    // OEM_2 '/'
        [0xC0] = 68,    // OEM_3 '`'
        [0xDB] = 71,    // OEM_4 '['
        [0xDC] = 73,    // OEM_5 '\\'
        [0xDD] = 72,    // OEM_6 ']'
        [0xDE] = 75,    // OEM_7 '\''
        [0xE2] = 73,    // OEM_102
    };

    static InputMapper()
    {
        // F1..F12 -> KEYCODE_F1(131) .. KEYCODE_F12(142)
        for (int i = 0; i < 12; i++) VirtualKeyToAndroid[0x70 + i] = 131 + i;

        // Digits 0-9 (VK 0x30..0x39) -> KEYCODE_0(7) .. KEYCODE_9(16)
        for (int i = 0; i < 10; i++) VirtualKeyToAndroid[0x30 + i] = 7 + i;

        // Letters A-Z (VK 0x41..0x5A) -> KEYCODE_A(29) .. KEYCODE_Z(54)
        for (int i = 0; i < 26; i++) VirtualKeyToAndroid[0x41 + i] = 29 + i;

        // Numpad 0-9 -> KEYCODE_NUMPAD_0(144) .. KEYCODE_NUMPAD_9(153)
        for (int i = 0; i < 10; i++) VirtualKeyToAndroid[0x60 + i] = 144 + i;
    }

    /// <summary>Returns the Android key code for a Windows virtual-key code, or null when unmapped.</summary>
    public static int? ToAndroidKeyCode(int virtualKey) =>
        VirtualKeyToAndroid.TryGetValue(virtualKey, out int code) ? code : null;

    public static int MetaStateFromModifiers(bool shift, bool ctrl, bool alt, bool capsLock)
    {
        int meta = 0;
        if (shift) meta |= MetaShiftOn;
        if (ctrl) meta |= MetaCtrlOn;
        if (alt) meta |= MetaAltOn;
        if (capsLock) meta |= MetaCapsLockOn;
        return meta;
    }

    public static KeyInputMessage? CreateKey(int virtualKey, bool isDown, int metaState, int repeat = 0)
    {
        int? code = ToAndroidKeyCode(virtualKey);
        if (code is null) return null;
        return new KeyInputMessage(isDown ? KeyAction.Down : KeyAction.Up, code.Value, metaState, repeat);
    }

    public static TouchInputMessage Touch(TouchAction action, int x, int y, int buttons = 0, int pointerId = 0, int pressure = 0) =>
        new(action, pointerId, buttons, x, y, pressure);

    /// <summary>Converts wheel notches into an Android scroll event. Positive vScroll scrolls content down.</summary>
    public static ScrollInputMessage Scroll(int x, int y, double horizontalNotches, double verticalNotches, double sensitivity = 1.0)
    {
        float h = (float)(horizontalNotches * sensitivity);
        float v = (float)(verticalNotches * sensitivity);
        return new ScrollInputMessage(x, y, h, v);
    }
}

/// <summary>Maps a point inside the host window onto the phone's framebuffer.</summary>
public readonly record struct StreamGeometry(int SurfaceWidth, int SurfaceHeight, int DeviceWidth, int DeviceHeight)
{
    /// <summary>Scale that fits the device into the surface while preserving aspect ratio.</summary>
    public double Scale => DeviceWidth <= 0 || DeviceHeight <= 0
        ? 1.0
        : Math.Min((double)SurfaceWidth / DeviceWidth, (double)SurfaceHeight / DeviceHeight);

    /// <summary>Returns false when the point falls into the letterbox area.</summary>
    public bool TryMapToDevice(double surfaceX, double surfaceY, out int deviceX, out int deviceY)
    {
        deviceX = deviceY = 0;
        if (DeviceWidth <= 0 || DeviceHeight <= 0) return false;

        double scale = Scale;
        double renderedW = DeviceWidth * scale;
        double renderedH = DeviceHeight * scale;
        double offsetX = (SurfaceWidth - renderedW) / 2.0;
        double offsetY = (SurfaceHeight - renderedH) / 2.0;

        double nx = (surfaceX - offsetX) / renderedW;
        double ny = (surfaceY - offsetY) / renderedH;
        if (nx < 0 || nx > 1 || ny < 0 || ny > 1) return false;

        deviceX = Math.Clamp((int)(nx * DeviceWidth), 0, DeviceWidth - 1);
        deviceY = Math.Clamp((int)(ny * DeviceHeight), 0, DeviceHeight - 1);
        return true;
    }
}

/// <summary>Tracks mouse state so Windows events become a coherent Android touch stream.</summary>
public sealed class MouseGestureTracker
{
    private bool _pressed;

    public bool IsPressed => _pressed;

    /// <summary>Returns the touch message for a move, or null when no touch is active and hover is disabled.</summary>
    public TouchInputMessage? OnMove(int deviceX, int deviceY, bool hoverEnabled)
    {
        if (_pressed) return InputMapper.Touch(TouchAction.Move, deviceX, deviceY, 1);
        return hoverEnabled ? InputMapper.Touch(TouchAction.HoverMove, deviceX, deviceY, 0) : null;
    }

    public TouchInputMessage OnDown(int deviceX, int deviceY)
    {
        _pressed = true;
        return InputMapper.Touch(TouchAction.Down, deviceX, deviceY, 1);
    }

    public TouchInputMessage OnUp(int deviceX, int deviceY)
    {
        _pressed = false;
        return InputMapper.Touch(TouchAction.Up, deviceX, deviceY, 0);
    }

    public TouchInputMessage? OnCancel()
    {
        if (!_pressed) return null;
        _pressed = false;
        return InputMapper.Touch(TouchAction.Cancel, 0, 0, 0);
    }
}
