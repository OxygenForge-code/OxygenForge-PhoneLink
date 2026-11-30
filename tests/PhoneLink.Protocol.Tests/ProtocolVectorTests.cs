using PhoneLink.Protocol;
using Xunit;

namespace PhoneLink.Protocol.Tests;

/// <summary>
/// Pins the wire format. The same fixture file is read by the Kotlin conformance check
/// (tests/android-protocol-check), so a change here fails on both platforms.
/// </summary>
public class ProtocolVectorTests
{
    public static IEnumerable<object[]> Vectors()
    {
        foreach (var (name, frame) in LoadVectors()) yield return [name, frame];
    }

    private static List<(string Name, byte[] Frame)> LoadVectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "fixtures", "protocol_vectors.txt");
        Assert.True(File.Exists(path), $"Missing fixture: {path}");
        var result = new List<(string, byte[])>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int space = line.IndexOf(' ');
            result.Add((line[..space], Convert.FromHexString(line[(space + 1)..].Trim())));
        }
        return result;
    }

    [Fact]
    public void Fixture_HasAllExpectedVectors()
    {
        var names = LoadVectors().Select(v => v.Name).ToList();
        Assert.Equal(17, names.Count);
        Assert.Contains("handshake", names);
        Assert.Contains("device_info", names);
        Assert.Contains("video_packet", names);
        Assert.Contains("text_unicode", names);
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void Fixture_EncodesToIdenticalBytes(string name, byte[] expected)
    {
        var rebuilt = Build(name);
        Assert.Equal(expected, Framing.Encode(rebuilt));
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public async Task Fixture_RoundTripsThroughReader(string name, byte[] frameBytes)
    {
        using var stream = new MemoryStream(frameBytes);
        var frame = await Framing.ReadAsync(stream, CancellationToken.None);
        Assert.NotNull(frame);
        using (frame)
        {
            var decoded = Framing.DecodePayload(frame!.Type, frame.Payload.Span);
            Assert.Equal(frameBytes, Framing.Encode(decoded));
        }
        GC.KeepAlive(name);
    }

    private static IProtocolMessage Build(string name) => name switch
    {
        "handshake" => new HandshakeMessage(ProtocolConstants.Version, true, false),
        "handshake_ack" => new HandshakeAckMessage(ProtocolConstants.Version, true, "ADB shell MediaProjection"),
        "device_info" => new DeviceInfoMessage(1, 1080, 2400, 450, VideoCodec.H264, 60, 8_000_000, 0,
            "SM-M526BR", "13", 33, "m52xq"),
        "video_packet" => new VideoPacketMessage
        {
            PresentationTimeUs = 1234567,
            Flags = FrameFlags.KeyFrame,
            Data = new byte[] { 0x00, 0x00, 0x00, 0x01, 0x65, 0xAA, 0xBB },
        },
        "touch_down" => new TouchInputMessage(TouchAction.Down, 0, 1, 540, 1200, 0),
        "touch_move" => new TouchInputMessage(TouchAction.Move, 0, 1, 541, 1199, 0),
        "touch_up" => new TouchInputMessage(TouchAction.Up, 0, 0, 541, 1199, 0),
        "key_down" => new KeyInputMessage(KeyAction.Down, 66, 0, 0),
        "key_up" => new KeyInputMessage(KeyAction.Up, 66, 0, 0),
        "text_input" => new TextInputMessage("hello world"),
        "text_unicode" => new TextInputMessage("h\u00e9llo w\u00f6rld \u2713"),
        "scroll" => new ScrollInputMessage(100, 200, -0.5f, 3.25f),
        "control_shutdown" => new ControlMessage(ControlCommand.Shutdown),
        "control_clipboard" => new ControlMessage(ControlCommand.SetClipboard, "copied"),
        "log" => new LogMessage("Chrome launched"),
        "stats" => new StatsMessage(60, 4200, 987654321, 3),
        "error" => new ErrorMessage(3, "encoder start failed"),
        _ => throw new Xunit.Sdk.XunitException($"No builder for vector '{name}'"),
    };
}
