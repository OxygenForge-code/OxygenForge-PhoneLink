using PhoneLink.Core;
using PhoneLink.Protocol;
using Xunit;

namespace PhoneLink.Core.Tests;

public class VideoFrameQueueTests
{
    private static ProtocolFrame Frame(int index) =>
        ProtocolFrame.FromOwned(MessageType.VideoPacket, FrameFlags.None, new byte[] { (byte)index });

    [Fact]
    public void Take_ReturnsPostedFramesInOrder()
    {
        using var queue = new VideoFrameQueue(3);
        queue.Post(Frame(1));
        queue.Post(Frame(2));

        using var first = queue.Take(100);
        using var second = queue.Take(100);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(1, first!.Payload.Span[0]);
        Assert.Equal(2, second!.Payload.Span[0]);
    }

    [Fact]
    public void Post_DropsOldestFrameWhenFull()
    {
        using var queue = new VideoFrameQueue(2);
        queue.Post(Frame(1));
        queue.Post(Frame(2));
        queue.Post(Frame(3));

        Assert.Equal(1, queue.DroppedFrames);

        using var first = queue.Take(100);
        using var second = queue.Take(100);
        Assert.Equal(2, first!.Payload.Span[0]);
        Assert.Equal(3, second!.Payload.Span[0]);
    }

    [Fact]
    public void Take_ReturnsNullOnTimeout()
    {
        using var queue = new VideoFrameQueue();
        Assert.Null(queue.Take(20));
    }

    [Fact]
    public void Clear_EmptiesQueue()
    {
        using var queue = new VideoFrameQueue(4);
        queue.Post(Frame(1));
        queue.Post(Frame(2));
        queue.Clear();
        Assert.Null(queue.Take(20));
    }

    [Fact]
    public void Post_AfterDispose_DoesNotThrow()
    {
        var queue = new VideoFrameQueue(1);
        queue.Dispose();
        queue.Post(Frame(1));
    }

    [Fact]
    public void Capacity_IsAtLeastOne()
    {
        using var queue = new VideoFrameQueue(0);
        queue.Post(Frame(7));
        using var taken = queue.Take(100);
        Assert.NotNull(taken);
    }
}

public class SettingsTests
{
    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"phonelink-settings-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new PhoneLinkSettings
            {
                LocalPort = 30001,
                RemotePort = 30002,
                MaxFps = 30,
                BitrateMbps = 12,
                Codec = "h265",
                PreferredSerial = "R58M12345AB",
            };
            settings.Save(path);

            var loaded = PhoneLinkSettings.Load(path);
            Assert.Equal(30001, loaded.LocalPort);
            Assert.Equal(30002, loaded.RemotePort);
            Assert.Equal(30, loaded.MaxFps);
            Assert.Equal(12, loaded.BitrateMbps);
            Assert.Equal("h265", loaded.Codec);
            Assert.Equal("R58M12345AB", loaded.PreferredSerial);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void Load_ReturnsDefaultsForMissingFile()
    {
        var loaded = PhoneLinkSettings.Load(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json"));
        Assert.Equal(27183, loaded.LocalPort);
        Assert.Equal(60, loaded.MaxFps);
        Assert.Equal("h264", loaded.Codec);
    }

    [Fact]
    public void Load_ReturnsDefaultsForCorruptFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"corrupt-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ this is not json");
            var loaded = PhoneLinkSettings.Load(path);
            Assert.Equal(27183, loaded.LocalPort);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}

public class LoggerTests
{
    [Fact]
    public void Logger_KeepsRecentEntriesAndRaisesEvents()
    {
        using var logger = new PhoneLinkLogger();
        var seen = new List<LogEntry>();
        logger.EntryWritten += seen.Add;

        logger.Info("Device", "connected");
        logger.Warn("Session", "slow");
        logger.Error("Video", "decoder failed");

        Assert.Equal(3, seen.Count);
        Assert.Equal(LogLevel.Warn, seen[1].Level);
        Assert.Contains("decoder failed", logger.Recent[2].Message);
    }

    [Fact]
    public void Logger_FormatsTimestampsForTheDebugConsole()
    {
        using var logger = new PhoneLinkLogger();
        logger.Info("Device", "ADB device detected");
        var line = logger.Recent[0].ToString();
        Assert.Matches(@"^\[\d{2}:\d{2}:\d{2}\.\d{3}\] \[INFO\] \[Device\] ADB device detected$", line);
    }

    [Fact]
    public void ScopedLogger_UsesItsOwnCategory()
    {
        using var logger = new PhoneLinkLogger();
        var scoped = new ScopedLogger(logger, "Video");
        scoped.Info("ignored", "frame decoded");
        Assert.Equal("Video", logger.Recent[0].Category);
    }
}
