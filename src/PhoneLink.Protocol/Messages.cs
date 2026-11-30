namespace PhoneLink.Protocol;

public interface IProtocolMessage
{
    MessageType Type { get; }
    void WriteTo(PayloadWriter writer);
}

/// <summary>Device -> PC: static capabilities of the phone at session start.</summary>
public sealed record DeviceInfoMessage(
    uint ProtocolVersion,
    int Width,
    int Height,
    int DensityDpi,
    VideoCodec Codec,
    int MaxFps,
    uint BitrateBps,
    int DisplayId,
    string Model,
    string AndroidRelease,
    int SdkInt,
    string DeviceName) : IProtocolMessage
{
    public MessageType Type => MessageType.DeviceInfo;

    public void WriteTo(PayloadWriter w) => w
        .WriteUInt32(ProtocolVersion)
        .WriteInt32(Width)
        .WriteInt32(Height)
        .WriteInt32(DensityDpi)
        .WriteByte((byte)Codec)
        .WriteInt32(MaxFps)
        .WriteUInt32(BitrateBps)
        .WriteInt32(DisplayId)
        .WriteString(Model)
        .WriteString(AndroidRelease)
        .WriteInt32(SdkInt)
        .WriteString(DeviceName);

    public static DeviceInfoMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new DeviceInfoMessage(
            r.ReadUInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
            (VideoCodec)r.ReadByte(), r.ReadInt32(), r.ReadUInt32(), r.ReadInt32(),
            r.ReadString(), r.ReadString(), r.ReadInt32(), r.ReadString());
    }
}

/// <summary>Device -> PC: one encoded access unit (Annex-B for H.264/HEVC).</summary>
public sealed class VideoPacketMessage : IProtocolMessage
{
    public MessageType Type => MessageType.VideoPacket;

    public long PresentationTimeUs { get; init; }
    public FrameFlags Flags { get; init; }
    public ReadOnlyMemory<byte> Data { get; init; } = ReadOnlyMemory<byte>.Empty;

    public bool IsKeyFrame => Flags.HasFlag(FrameFlags.KeyFrame);

    public void WriteTo(PayloadWriter w)
    {
        w.WriteInt64(PresentationTimeUs).WriteUInt32((uint)Flags).WriteUInt32((uint)Data.Length);
        w.WriteBytes(Data.Span);
    }

    public static VideoPacketMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        long pts = r.ReadInt64();
        var flags = (FrameFlags)r.ReadUInt32();
        int len = (int)r.ReadUInt32();
        return new VideoPacketMessage { PresentationTimeUs = pts, Flags = flags, Data = r.ReadBytes(len).ToArray() };
    }

}
public sealed record TouchInputMessage(TouchAction Action, int PointerId, int Buttons, int X, int Y, int Pressure)
    : IProtocolMessage
{
    public MessageType Type => MessageType.TouchInput;

    public void WriteTo(PayloadWriter w) => w
        .WriteByte((byte)Action)
        .WriteByte((byte)PointerId)
        .WriteUInt16((ushort)Buttons)
        .WriteInt32(X)
        .WriteInt32(Y)
        .WriteUInt16((ushort)Pressure)
        .WriteUInt16(0);

    public static TouchInputMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        var m = new TouchInputMessage((TouchAction)r.ReadByte(), r.ReadByte(), r.ReadUInt16(),
            r.ReadInt32(), r.ReadInt32(), r.ReadUInt16());
        return m;
    }
}

public sealed record KeyInputMessage(KeyAction Action, int AndroidKeyCode, int MetaState, int Repeat)
    : IProtocolMessage
{
    public MessageType Type => MessageType.KeyInput;

    public void WriteTo(PayloadWriter w) => w
        .WriteByte((byte)Action)
        .WriteByte((byte)Repeat)
        .WriteUInt16((ushort)MetaState)
        .WriteInt32(AndroidKeyCode);

    public static KeyInputMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        var action = (KeyAction)r.ReadByte();
        int repeat = r.ReadByte();
        int meta = r.ReadUInt16();
        int keyCode = r.ReadInt32();
        return new KeyInputMessage(action, keyCode, meta, repeat);
    }
}

public sealed record TextInputMessage(string Text) : IProtocolMessage
{
    public MessageType Type => MessageType.TextInput;
    public void WriteTo(PayloadWriter w) => w.WriteString(Text);
    public static TextInputMessage Decode(ReadOnlySpan<byte> payload) => new(new PayloadReader(payload).ReadString());
}

public sealed record ScrollInputMessage(int X, int Y, float HScroll, float VScroll) : IProtocolMessage
{
    public MessageType Type => MessageType.ScrollInput;

    public void WriteTo(PayloadWriter w) => w
        .WriteInt32(X).WriteInt32(Y).WriteSingle(HScroll).WriteSingle(VScroll).WriteUInt32(0);

    public static ScrollInputMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new ScrollInputMessage(r.ReadInt32(), r.ReadInt32(), r.ReadSingle(), r.ReadSingle());
    }
}

public sealed record ControlMessage(ControlCommand Command, string? Text = null) : IProtocolMessage
{
    public MessageType Type => MessageType.Control;

    public void WriteTo(PayloadWriter w)
    {
        w.WriteByte((byte)Command);
        w.WriteByte(Text is not null);
        w.WriteString(Text ?? string.Empty);
    }

    public static ControlMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        var cmd = (ControlCommand)r.ReadByte();
        bool hasText = r.ReadBool();
        string text = r.ReadString();
        return new ControlMessage(cmd, hasText ? text : null);
    }
}

public sealed record LogMessage(string Text) : IProtocolMessage
{
    public MessageType Type => MessageType.Log;
    public void WriteTo(PayloadWriter w) => w.WriteString(Text);
    public static LogMessage Decode(ReadOnlySpan<byte> payload) => new(new PayloadReader(payload).ReadString());
}

/// <summary>Device -> PC: encoder throughput counters, emitted once per second.</summary>
public sealed record StatsMessage(int Fps, int EncodeTimeUs, long TotalBytes, int DroppedFrames) : IProtocolMessage
{
    public MessageType Type => MessageType.Stats;

    public void WriteTo(PayloadWriter w) => w
        .WriteUInt16((ushort)Fps).WriteUInt16(0).WriteInt32(EncodeTimeUs).WriteInt64(TotalBytes).WriteInt32(DroppedFrames);

    public static StatsMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        int fps = r.ReadUInt16();
        r.ReadUInt16();
        int encodeUs = r.ReadInt32();
        long bytes = r.ReadInt64();
        int dropped = r.ReadInt32();
        return new StatsMessage(fps, encodeUs, bytes, dropped);
    }
}

public sealed record HandshakeMessage(uint Version, bool RequestVideo, bool RequestAudio) : IProtocolMessage
{
    public MessageType Type => MessageType.Handshake;

    public void WriteTo(PayloadWriter w) => w
        .WriteUInt32(Version).WriteByte(RequestVideo).WriteByte(RequestAudio).WriteUInt16(0);

    public static HandshakeMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new HandshakeMessage(r.ReadUInt32(), r.ReadBool(), r.ReadBool());
    }
}

public sealed record HandshakeAckMessage(uint Version, bool Accepted, string Message) : IProtocolMessage
{
    public MessageType Type => MessageType.HandshakeAck;

    public void WriteTo(PayloadWriter w) => w.WriteUInt32(Version).WriteByte(Accepted).WriteByte(0).WriteString(Message);

    public static HandshakeAckMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        uint version = r.ReadUInt32();
        bool accepted = r.ReadBool();
        r.ReadByte(); // reserved
        return new HandshakeAckMessage(version, accepted, r.ReadString());
    }
}

public sealed record ErrorMessage(int Code, string Message) : IProtocolMessage
{
    public MessageType Type => MessageType.Error;
    public void WriteTo(PayloadWriter w) => w.WriteInt32(Code).WriteString(Message);
    public static ErrorMessage Decode(ReadOnlySpan<byte> payload)
    {
        var r = new PayloadReader(payload);
        return new ErrorMessage(r.ReadInt32(), r.ReadString());
    }
}
