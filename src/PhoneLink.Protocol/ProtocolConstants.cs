namespace PhoneLink.Protocol;

/// <summary>
/// Frozen constants of the PhoneLink wire protocol (version 1).
/// Both the Windows client and the Android companion must agree on every value here.
/// </summary>
public static class ProtocolConstants
{
    /// <summary>Frame magic, written little-endian as bytes 0x4C 0x50 ("LP").</summary>
    public const ushort Magic = 0x504C;

    /// <summary>u16 magic, u8 type, u8 flags, u32 payloadLength.</summary>
    public const int HeaderSize = 8;

    /// <summary>Hard cap so a corrupt length field cannot exhaust memory.</summary>
    public const int MaxPayloadSize = 32 * 1024 * 1024;

    public const uint Version = 1;
}

[Flags]
public enum FrameFlags : byte
{
    None = 0,
    KeyFrame = 1,
    CodecConfig = 2,
    EndOfStream = 4,
}

public enum MessageType : byte
{
    DeviceInfo = 0x01,
    VideoPacket = 0x02,
    AudioPacket = 0x03,
    TouchInput = 0x10,
    KeyInput = 0x11,
    TextInput = 0x12,
    ScrollInput = 0x13,
    Control = 0x14,
    Log = 0x20,
    Stats = 0x21,
    Handshake = 0x30,
    HandshakeAck = 0x31,
    Error = 0x7F,
}

public enum VideoCodec : byte
{
    H264 = 0,
    H265 = 1,
}

public enum TouchAction : byte
{
    Down = 0,
    Up = 1,
    Move = 2,
    Cancel = 3,
    HoverMove = 4,
}

public enum KeyAction : byte
{
    Down = 0,
    Up = 1,
}

public enum ControlCommand : byte
{
    Shutdown = 0,
    RequestKeyFrame = 1,
    RotateDevice = 2,
    ScreenOff = 3,
    ScreenOn = 4,
    Back = 5,
    Home = 6,
    AppSwitch = 7,
    SetClipboard = 8,
    SetPowerMode = 9,
}

public sealed class ProtocolException : Exception
{
    public ProtocolException(string message) : base(message) { }
}
