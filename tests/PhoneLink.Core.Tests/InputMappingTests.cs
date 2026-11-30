using PhoneLink.Core;
using PhoneLink.Protocol;
using Xunit;

namespace PhoneLink.Core.Tests;

public class InputMappingTests
{
    [Theory]
    [InlineData(0x0D, 66)]   // Enter
    [InlineData(0x08, 67)]   // Backspace
    [InlineData(0x09, 61)]   // Tab
    [InlineData(0x1B, 111)]  // Escape
    [InlineData(0x20, 62)]   // Space
    [InlineData(0x25, 21)]   // Left arrow
    [InlineData(0x27, 22)]   // Right arrow
    [InlineData(0x26, 19)]   // Up arrow
    [InlineData(0x28, 20)]   // Down arrow
    [InlineData(0x41, 29)]   // 'A'
    [InlineData(0x5A, 54)]   // 'Z'
    [InlineData(0x30, 7)]    // '0'
    [InlineData(0x39, 16)]   // '9'
    [InlineData(0x70, 131)]  // F1
    [InlineData(0x7B, 142)]  // F12
    public void ToAndroidKeyCode_MapsWindowsVirtualKeys(int virtualKey, int expected)
    {
        Assert.Equal(expected, InputMapper.ToAndroidKeyCode(virtualKey));
    }

    [Fact]
    public void ToAndroidKeyCode_ReturnsNullForUnmapped()
    {
        Assert.Null(InputMapper.ToAndroidKeyCode(0xFF));
    }

    [Fact]
    public void CreateKey_ProducesProtocolMessage()
    {
        var message = InputMapper.CreateKey(0x0D, isDown: true, metaState: 0, repeat: 2);
        Assert.NotNull(message);
        Assert.Equal(KeyAction.Down, message!.Action);
        Assert.Equal(66, message.AndroidKeyCode);
        Assert.Equal(2, message.Repeat);
    }

    [Fact]
    public void CreateKey_ReturnsNullForUnmappedKey()
    {
        Assert.Null(InputMapper.CreateKey(0xFE, true, 0));
    }

    [Theory]
    [InlineData(true, false, false, false, InputMapper.MetaShiftOn)]
    [InlineData(false, true, false, false, InputMapper.MetaCtrlOn)]
    [InlineData(false, false, true, false, InputMapper.MetaAltOn)]
    [InlineData(true, true, false, false, InputMapper.MetaShiftOn | InputMapper.MetaCtrlOn)]
    [InlineData(false, false, false, true, InputMapper.MetaCapsLockOn)]
    public void MetaStateFromModifiers_CombinesBits(bool shift, bool ctrl, bool alt, bool caps, int expected)
    {
        Assert.Equal(expected, InputMapper.MetaStateFromModifiers(shift, ctrl, alt, caps));
    }

    [Fact]
    public void Scroll_AppliesSensitivity()
    {
        var scroll = InputMapper.Scroll(10, 20, 1, -3, sensitivity: 0.5);
        Assert.Equal(10, scroll.X);
        Assert.Equal(0.5f, scroll.HScroll);
        Assert.Equal(-1.5f, scroll.VScroll);
    }

    [Fact]
    public void Geometry_MapsCentreOfSurfaceToCentreOfDevice()
    {
        var geometry = new StreamGeometry(SurfaceWidth: 800, SurfaceHeight: 800, DeviceWidth: 1080, DeviceHeight: 2400);
        Assert.True(geometry.TryMapToDevice(400, 400, out int x, out int y));
        Assert.Equal(540, x);
        Assert.Equal(1200, y);
    }

    [Fact]
    public void Geometry_RejectsLetterboxClicks()
    {
        // 1080x2400 device in an 800x800 surface renders as 360x800 centred horizontally.
        var geometry = new StreamGeometry(800, 800, 1080, 2400);
        Assert.False(geometry.TryMapToDevice(10, 400, out _, out _));
        Assert.True(geometry.TryMapToDevice(400, 400, out _, out _));
    }

    [Fact]
    public void Geometry_MapsCornersWithinBounds()
    {
        var geometry = new StreamGeometry(540, 1200, 1080, 2400);
        Assert.True(geometry.TryMapToDevice(0, 0, out int x0, out int y0));
        Assert.Equal(0, x0);
        Assert.Equal(0, y0);

        Assert.True(geometry.TryMapToDevice(539, 1199, out int x1, out int y1));
        Assert.True(x1 <= 1079);
        Assert.True(y1 <= 2399);
    }

    [Fact]
    public void MouseTracker_EmitsDownMoveUpSequence()
    {
        var tracker = new MouseGestureTracker();
        Assert.False(tracker.IsPressed);

        var down = tracker.OnDown(10, 20);
        Assert.Equal(TouchAction.Down, down.Action);
        Assert.True(tracker.IsPressed);

        var move = tracker.OnMove(15, 25, hoverEnabled: true);
        Assert.NotNull(move);
        Assert.Equal(TouchAction.Move, move!.Action);
        Assert.Equal(1, move.Buttons);

        var up = tracker.OnUp(15, 25);
        Assert.Equal(TouchAction.Up, up.Action);
        Assert.False(tracker.IsPressed);
    }

    [Fact]
    public void MouseTracker_UsesHoverWhenIdle()
    {
        var tracker = new MouseGestureTracker();
        var hover = tracker.OnMove(5, 6, hoverEnabled: true);
        Assert.NotNull(hover);
        Assert.Equal(TouchAction.HoverMove, hover!.Action);

        Assert.Null(tracker.OnMove(5, 6, hoverEnabled: false));
    }

    [Fact]
    public void MouseTracker_CancelOnlyWhenPressed()
    {
        var tracker = new MouseGestureTracker();
        Assert.Null(tracker.OnCancel());
        tracker.OnDown(1, 1);
        var cancel = tracker.OnCancel();
        Assert.NotNull(cancel);
        Assert.Equal(TouchAction.Cancel, cancel!.Action);
        Assert.False(tracker.IsPressed);
    }
}

public class AppCatalogTests
{
    [Fact]
    public void FromComponent_ResolvesKnownChromeName()
    {
        var app = AppCatalog.FromComponent("com.android.chrome/com.google.android.apps.chrome.Main");
        Assert.Equal("com.android.chrome", app.Package);
        Assert.Equal("com.google.android.apps.chrome.Main", app.Activity);
        Assert.Equal("Chrome", app.DisplayName);
        Assert.True(app.HasExplicitActivity);
    }

    [Fact]
    public void FromComponent_ExpandsRelativeActivityName()
    {
        var app = AppCatalog.FromComponent("com.android.settings/.Settings");
        Assert.Equal("com.android.settings.Settings", app.Activity);
        Assert.Equal("Settings", app.DisplayName);
    }

    [Theory]
    [InlineData("com.example.cool_app", "Cool App")]
    [InlineData("org.mozilla.firefox", "Firefox")]
    [InlineData("a.b.c", "C")]
    public void Prettify_MakesReadableNames(string package, string expected)
    {
        Assert.Equal(expected, AppCatalog.Prettify(package));
    }

    [Fact]
    public void FromComponents_DeduplicatesAndSorts()
    {
        var apps = AppCatalog.FromComponents(new[]
        {
            "com.whatsapp/com.whatsapp.Main",
            "com.android.chrome/com.google.android.apps.chrome.Main",
            "com.whatsapp/com.whatsapp.MainActivity",
        });
        Assert.Equal(2, apps.Count);
        Assert.Equal("Chrome", apps[0].DisplayName);
        Assert.Equal("WhatsApp", apps[1].DisplayName);
    }

    [Fact]
    public void Filter_MatchesNameOrPackage()
    {
        var apps = AppCatalog.FromComponents(new[]
        {
            "com.android.chrome/com.google.android.apps.chrome.Main",
            "com.whatsapp/com.whatsapp.Main",
            "org.telegram.messenger/org.telegram.ui.LaunchActivity",
        });

        Assert.Single(AppCatalog.Filter(apps, "whats"));
        Assert.Single(AppCatalog.Filter(apps, "telegram"));
        Assert.Equal(3, AppCatalog.Filter(apps, "").Count());
        Assert.Empty(AppCatalog.Filter(apps, "nope"));
    }
}
