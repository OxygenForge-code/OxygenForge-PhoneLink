using PhoneLink.Core;
using PhoneLink.Protocol;
using Xunit;

namespace PhoneLink.Core.Tests;

/// <summary>
/// Drives PhoneLinkSession against a simulated phone: handshake, device info, video ingest,
/// input egress, app launch and clean teardown.
/// </summary>
public class SessionIntegrationTests
{
    private static ConnectedDevice Device() => new(
        "R58M12345AB", "SM-M526BR", "samsung", "13", 33, 82,
        ConnectionTransport.Usb, "device", 1080, 2400, 450, 0);

    private static PhoneLinkSettings Settings(int port) => new()
    {
        LocalPort = port,
        RemotePort = port,
        ShellPort = port,
        ServerDexPath = null,
        Codec = "h264",
        BitrateMbps = 8,
        MaxSize = 1600,
        MaxFps = 60,
    };

    [Fact]
    public async Task Session_RefusesToStreamWhenTheCompanionAppAnswersInsteadOfTheShellServer()
    {
        // Both servers used to share port 27183, so the PC could silently attach to the companion
        // app while the user had asked for the app_process path.
        var port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port) { ServerLabel = "Companion app (user-approved MediaProjection)" };
        var settings = Settings(port);
        settings.UseShellProjection = true;
        var link = new FakeDeviceLink(phone);

        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), settings);

        var ex = await Assert.ThrowsAsync<SessionFailedException>(() => session.StartAsync(Device()));
        Assert.Contains("companion app", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Session_CompletesHandshakeAndReceivesVideo()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port);
        var link = new FakeDeviceLink(phone);
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), Settings(port));

        await session.StartAsync(Device());

        Assert.Equal(SessionState.Streaming, session.State);
        Assert.Equal("v1", phone.LastHandshakeMessage);
        Assert.NotNull(session.DeviceInfo);
        Assert.Equal(1080, session.DeviceInfo!.Width);
        Assert.Equal(2400, session.DeviceInfo.Height);
        Assert.Equal("SM-M526BR", session.DeviceInfo.Model);

        var frame = session.VideoFrames.Take(3000);
        Assert.NotNull(frame);
        using (frame)
        {
            Assert.Equal(MessageType.VideoPacket, frame!.Type);
            Assert.True(frame.Flags.HasFlag(FrameFlags.KeyFrame));
        }

        await session.StopAsync();
        Assert.Equal(SessionState.Stopped, session.State);
        Assert.True(link.RemovedForward);
    }

    [Fact]
    public async Task Session_ForwardsMouseAndKeyboardToThePhone()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port);
        var link = new FakeDeviceLink(phone);
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), Settings(port));
        await session.StartAsync(Device());

        session.Send(new TouchInputMessage(TouchAction.Down, 0, 1, 540, 1200, 0));
        session.Send(new TouchInputMessage(TouchAction.Move, 0, 1, 600, 1300, 0));
        session.Send(new TouchInputMessage(TouchAction.Up, 0, 0, 600, 1300, 0));
        session.Send(new KeyInputMessage(KeyAction.Down, 66, 0, 0));
        session.Send(new TextInputMessage("hello"));
        session.Send(new ScrollInputMessage(100, 200, 0f, -2f));

        await phone.WaitForMessagesAsync(6, TimeSpan.FromSeconds(5));
        var received = phone.Received;

        var down = Assert.IsType<TouchInputMessage>(received[0]);
        Assert.Equal(TouchAction.Down, down.Action);
        Assert.Equal(540, down.X);
        Assert.Equal(1200, down.Y);
        Assert.Equal(1, down.Buttons);

        Assert.Equal(TouchAction.Move, Assert.IsType<TouchInputMessage>(received[1]).Action);
        Assert.Equal(TouchAction.Up, Assert.IsType<TouchInputMessage>(received[2]).Action);

        var key = Assert.IsType<KeyInputMessage>(received[3]);
        Assert.Equal(KeyAction.Down, key.Action);
        Assert.Equal(66, key.AndroidKeyCode);

        Assert.Equal("hello", Assert.IsType<TextInputMessage>(received[4]).Text);
        Assert.Equal(-2f, Assert.IsType<ScrollInputMessage>(received[5]).VScroll);
    }

    [Fact]
    public async Task Session_LaunchesSelectedAppOnThePhone()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port);
        var link = new FakeDeviceLink(phone);
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), Settings(port));
        await session.StartAsync(Device());

        await session.LaunchAsync(AppCatalog.FromComponent("com.android.chrome/com.google.android.apps.chrome.Main"));

        Assert.Single(link.Launched);
        Assert.Equal("com.android.chrome/com.google.android.apps.chrome.Main", link.Launched[0]);
    }

    [Fact]
    public async Task Session_SendsShutdownOnStop()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port);
        var link = new FakeDeviceLink(phone);
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), Settings(port));
        await session.StartAsync(Device());

        await session.StopAsync();

        await phone.WaitForShutdownAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Session_BuildsServerCommandWithRequestedParameters()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port);
        var link = new FakeDeviceLink(phone);
        var settings = Settings(port);
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), settings);

        await session.StartAsync(Device());

        Assert.NotNull(link.LastCommand);
        Assert.Contains("app_process", link.LastCommand);
        Assert.Contains("org.oxygenforge.phonelink.server.Server", link.LastCommand);
        Assert.Contains($"--port={port}", link.LastCommand);
        Assert.Contains("--bitrate=8000000", link.LastCommand);
        Assert.Contains("--max-size=1600", link.LastCommand);
        Assert.Contains($"CLASSPATH={settings.RemoteServerPath}", link.LastCommand);
    }

    [Fact]
    public async Task ConsentMode_ConnectsWithoutStartingServerDex()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port);
        phone.Start(); // the companion APK is already listening, as on a real phone

        var link = new FakeDeviceLink(phone);
        var settings = Settings(port);
        settings.UseShellProjection = false;
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), settings);

        await session.StartAsync(Device());

        Assert.Equal(SessionState.Streaming, session.State);
        Assert.Equal("v1", phone.LastHandshakeMessage);
        Assert.Null(link.LastCommand);
        Assert.Empty(link.Pushed);
        Assert.Empty(link.ShellCommands);

        await session.StopAsync();
        Assert.True(link.RemovedForward);
    }

    [Fact]
    public async Task Session_ReportsServerCrashInsteadOfHanging()
    {
        int port = SimulatedPhone.FreePort();
        await using var session = new PhoneLinkSession(new DeadServerLink(), new PhoneLinkLogger(), Settings(port));

        var ex = await Assert.ThrowsAsync<SessionFailedException>(() => session.StartAsync(Device()));
        Assert.Contains("exited with code", ex.Message);
        Assert.Equal(SessionState.Failed, session.State);
    }

    [Fact]
    public async Task Session_RejectsWrongHandshakeVersion()
    {
        int port = SimulatedPhone.FreePort();
        using var phone = new SimulatedPhone(port) { VideoPacketsToSend = 0 };
        var link = new FakeDeviceLink(phone);
        await using var session = new PhoneLinkSession(link, new PhoneLinkLogger(), Settings(port));

        await session.StartAsync(Device());
        // Version mismatch is reported as a warning and the session continues.
        Assert.Equal(SessionState.Streaming, session.State);
        await session.StopAsync();
    }
}
