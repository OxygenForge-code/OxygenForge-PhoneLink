using PhoneLink.Adb;
using Xunit;

namespace PhoneLink.Core.Tests;

public class AdbParserTests
{
    [Fact]
    public void ParseDevices_ReadsGalaxyM52()
    {
        const string output = """
            List of devices attached
            R58M12345AB	device product:m52xqxx model:SM_M526BR device:m52xq transport_id:3

            """;
        var devices = AdbOutputParser.ParseDevices(output);
        var device = Assert.Single(devices);
        Assert.Equal("R58M12345AB", device.Serial);
        Assert.Equal("device", device.State);
        Assert.Equal("SM M526BR", device.Model);
        Assert.Equal("m52xqxx", device.Product);
        Assert.Equal("3", device.TransportId);
        Assert.True(device.IsUsable);
    }

    [Fact]
    public void ParseDevices_HandlesUnauthorizedAndOffline()
    {
        const string output = """
            List of devices attached
            R58M12345AB	unauthorized usb:1-1 transport_id:1
            192.168.1.44:5555	offline transport_id:2

            """;
        var devices = AdbOutputParser.ParseDevices(output);
        Assert.Equal(2, devices.Count);
        Assert.False(devices[0].IsUsable);
        Assert.False(devices[1].IsUsable);
    }

    [Fact]
    public void ParseDevices_IgnoresDaemonNoise()
    {
        const string output = """
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached

            """;
        Assert.Empty(AdbOutputParser.ParseDevices(output));
    }

    [Fact]
    public void ParseBatteryLevel_FindsLevel()
    {
        const string output = """
            Current Battery Service state:
              AC powered: false
              USB powered: true
              level: 87
              scale: 100
            """;
        Assert.Equal(87, AdbOutputParser.ParseBatteryLevel(output));
    }

    [Fact]
    public void ParseBatteryLevel_ReturnsNullWhenMissing()
    {
        Assert.Null(AdbOutputParser.ParseBatteryLevel("garbage"));
    }

    [Fact]
    public void ParseWmSize_PrefersOverride()
    {
        const string output = """
            Physical size: 1080x2400
            Override size: 720x1600
            """;
        Assert.Equal((720, 1600), AdbOutputParser.ParseWmSize(output));
    }

    [Fact]
    public void ParseWmSize_FallsBackToPhysical()
    {
        Assert.Equal((1080, 2400), AdbOutputParser.ParseWmSize("Physical size: 1080x2400"));
    }

    [Fact]
    public void ParseWmDensity_PrefersOverride()
    {
        const string output = """
            Physical density: 450
            Override density: 300
            """;
        Assert.Equal(300, AdbOutputParser.ParseWmDensity(output));
    }

    [Fact]
    public void ParseLaunchableComponents_ExtractsAndSorts()
    {
        const string output = """
            priority=0 preferredOrder=0 match=0x108000 specificIndex=-1 isDefault=true
            com.android.chrome/com.google.android.apps.chrome.Main
            com.sec.android.app.myfiles/com.sec.android.app.myfiles.MainActivity
            com.android.settings/.Settings
            """;
        var components = AdbOutputParser.ParseLaunchableComponents(output);
        Assert.Equal(3, components.Count);
        Assert.Contains("com.android.chrome/com.google.android.apps.chrome.Main", components);
        Assert.Contains("com.android.settings/.Settings", components);
        Assert.DoesNotContain(components, c => c.Contains("priority="));
    }

    [Fact]
    public void ParsePackageList_StripsPrefix()
    {
        const string output = """
            package:com.android.chrome
            package:org.telegram.messenger
            """;
        var packages = AdbOutputParser.ParsePackageList(output);
        Assert.Equal(new[] { "com.android.chrome", "org.telegram.messenger" }, packages);
    }

    [Fact]
    public void ParseGetProp_MapsValuesToKeysInOrder()
    {
        var keys = new[] { "ro.product.model", "ro.build.version.release", "ro.build.version.sdk" };
        const string output = "SM-M526BR\n13\n33\n";
        var props = AdbOutputParser.ParseGetProp(output, keys);
        Assert.Equal("SM-M526BR", props["ro.product.model"]);
        Assert.Equal("13", props["ro.build.version.release"]);
        Assert.Equal("33", props["ro.build.version.sdk"]);
    }

    [Fact]
    public void ParseRotationDegrees_ReadsMRotation()
    {
        Assert.Equal(90, AdbOutputParser.ParseRotationDegrees("  mRotation=1 mPendingRotation=0"));
        Assert.Equal(0, AdbOutputParser.ParseRotationDegrees("nothing here"));
    }
    [Fact]
    public void ParseGetPropDump_ReadsEveryKeyFromOneDump()
    {
        // Real shape of `adb shell getprop`, including the CRLF adb emits on Windows.
        const string output =
            "[ro.product.model]: [SM-M526BR]\r\n" +
            "[ro.product.manufacturer]: [samsung]\r\n" +
            "[ro.build.version.release]: [13]\r\n" +
            "[ro.build.version.sdk]: [33]\r\n" +
            "[ro.product.device]: [m52xq]\r\n" +
            "[persist.sys.locale]: [tr-TR]\r\n";
        string[] keys =
        [
            "ro.product.model", "ro.product.manufacturer", "ro.build.version.release",
            "ro.build.version.sdk", "ro.product.device",
        ];

        var props = AdbOutputParser.ParseGetPropDump(output, keys);

        Assert.Equal("SM-M526BR", props["ro.product.model"]);
        Assert.Equal("samsung", props["ro.product.manufacturer"]);
        Assert.Equal("13", props["ro.build.version.release"]);
        Assert.Equal("33", props["ro.build.version.sdk"]);
        Assert.Equal("m52xq", props["ro.product.device"]);
    }

    [Fact]
    public void ParseGetPropDump_ReturnsEmptyStringForMissingKeys()
    {
        const string output = "[ro.product.model]: [Pixel]\n";

        var props = AdbOutputParser.ParseGetPropDump(output, ["ro.product.model", "ro.build.version.sdk"]);

        Assert.Equal("Pixel", props["ro.product.model"]);
        Assert.Equal(string.Empty, props["ro.build.version.sdk"]);
    }
}

public class PsDumpTests
{
    private const string Dump = """
        USER           PID  PPID     VSZ    RSS WCHAN            ADDR S NAME
        root             1     0 12345678  2345 0                   0 S init
        shell         9123  1234 23456789  5678 0                   0 S org.oxygenforge
        shell         9124  9123 23456789  5678 0                   0 S sh
        u0_a123       9410   512 34567890  6789 0                   0 S com.android.chrome
        """;

    [Fact]
    public void ParsePids_FindsTheTruncatedServerProcess()
    {
        var pids = PhoneLink.Adb.AdbOutputParser.ParsePids(Dump, "oxygenforge");
        Assert.Equal(new[] { 9123 }, pids);
    }

    [Fact]
    public void ParsePids_IgnoresTheHeaderAndUnrelatedProcesses()
    {
        var pids = PhoneLink.Adb.AdbOutputParser.ParsePids(Dump, "oxygenforge");
        Assert.DoesNotContain(1, pids);
        Assert.DoesNotContain(9410, pids);
    }

    [Fact]
    public void ParsePids_ReturnsNothingForAnEmptyDump()
    {
        Assert.Empty(PhoneLink.Adb.AdbOutputParser.ParsePids(string.Empty, "oxygenforge"));
    }

    [Fact]
    public void ParsePids_HandlesCrlfFromAdbOnWindows()
    {
        var crlf = Dump.Replace("\n", "\r\n");
        Assert.Equal(new[] { 9123 }, PhoneLink.Adb.AdbOutputParser.ParsePids(crlf, "oxygenforge"));
    }
}
