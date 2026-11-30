using System.Buffers;
using System.Buffers.Binary;

namespace PhoneLink.Protocol;

/// <summary>A decoded frame whose payload memory is only valid until <see cref="Dispose"/>.</summary>
public sealed class ProtocolFrame : IDisposable
{
    private byte[]? _buffer;
    private readonly bool _pooled;

    public MessageType Type { get; }
    public FrameFlags Flags { get; }
    public ReadOnlyMemory<byte> Payload { get; }

    internal ProtocolFrame(MessageType type, FrameFlags flags, byte[] buffer, int payloadLength)
        : this(type, flags, buffer, payloadLength, pooled: true)
    {
    }

    private ProtocolFrame(MessageType type, FrameFlags flags, byte[] buffer, int payloadLength, bool pooled)
    {
        Type = type;
        Flags = flags;
        _buffer = buffer;
        _pooled = pooled;
        Payload = buffer.AsMemory(0, payloadLength);
    }

    /// <summary>Frame built over a private copy (no pooling, nothing to return).</summary>
    public static ProtocolFrame FromOwned(MessageType type, FrameFlags flags, ReadOnlyMemory<byte> payload) =>
        new(type, flags, payload.ToArray(), payload.Length, pooled: false);

    public void Dispose()
    {
        var buffer = _buffer;
        _buffer = null;
        if (buffer is not null && _pooled) ArrayPool<byte>.Shared.Return(buffer);
    }
}

/// <summary>
/// Length-prefixed binary framing over a byte stream.
/// Header: u16 magic | u8 type | u8 flags | u32 payloadLength (all little-endian).
/// </summary>
public static class Framing
{
    public static int WriteHeader(Span<byte> destination, MessageType type, FrameFlags flags, int payloadLength)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(destination, ProtocolConstants.Magic);
        destination[2] = (byte)type;
        destination[3] = (byte)flags;
        BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(4), (uint)payloadLength);
        return ProtocolConstants.HeaderSize;
    }

    /// <summary>Encodes a message into a single contiguous buffer (header + payload) for one socket write.</summary>
    public static byte[] Encode(IProtocolMessage message, FrameFlags flags = FrameFlags.None)
    {
        // Video packets carry their flags inside the payload; mirror them into the header so a
        // reader can classify a frame without parsing it.
        if (message is VideoPacketMessage video) flags = video.Flags;

        var body = new PayloadWriter(256);
        message.WriteTo(body);
        var buffer = new byte[ProtocolConstants.HeaderSize + body.Length];
        WriteHeader(buffer, message.Type, flags, body.Length);
        body.Span.CopyTo(buffer.AsSpan(ProtocolConstants.HeaderSize));
        return buffer;
    }

    public static async ValueTask WriteAsync(Stream stream, ReadOnlyMemory<byte> encoded, CancellationToken ct)
    {
        await stream.WriteAsync(encoded, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async ValueTask WriteMessageAsync(Stream stream, IProtocolMessage message, CancellationToken ct,
        FrameFlags flags = FrameFlags.None)
    {
        await WriteAsync(stream, Encode(message, flags), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one frame. Returns null on a clean EOF. Throws <see cref="ProtocolException"/> on a
    /// malformed header so the caller can surface a precise diagnostic instead of hanging.
    /// </summary>
    public static async ValueTask<ProtocolFrame?> ReadAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[ProtocolConstants.HeaderSize];
        int read = await ReadAtLeastAsync(stream, header, ct).ConfigureAwait(false);
        if (read == 0) return null;
        if (read < header.Length)
            throw new ProtocolException($"Truncated frame header: got {read} of {header.Length} bytes.");

        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(header);
        if (magic != ProtocolConstants.Magic)
            throw new ProtocolException($"Bad frame magic 0x{magic:X4} (expected 0x{ProtocolConstants.Magic:X4}).");

        var type = (MessageType)header[2];
        var flags = (FrameFlags)header[3];
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        if (length > ProtocolConstants.MaxPayloadSize)
            throw new ProtocolException($"Frame payload of {length} bytes exceeds limit of {ProtocolConstants.MaxPayloadSize}.");

        var rented = ArrayPool<byte>.Shared.Rent((int)Math.Max(length, 1));
        try
        {
            if (length > 0)
            {
                int got = await ReadAtLeastAsync(stream, rented.AsMemory(0, (int)length), ct).ConfigureAwait(false);
                if (got < (int)length)
                    throw new ProtocolException($"Truncated frame payload: got {got} of {length} bytes.");
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(rented);
            throw;
        }

        return new ProtocolFrame(type, flags, rented, (int)length);
    }

    private static async ValueTask<int> ReadAtLeastAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.Slice(total), ct).ConfigureAwait(false);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    public static IProtocolMessage DecodePayload(MessageType type, ReadOnlySpan<byte> payload) => type switch
    {
        MessageType.DeviceInfo => DeviceInfoMessage.Decode(payload),
        MessageType.VideoPacket => VideoPacketMessage.Decode(payload),
        MessageType.TouchInput => TouchInputMessage.Decode(payload),
        MessageType.KeyInput => KeyInputMessage.Decode(payload),
        MessageType.TextInput => TextInputMessage.Decode(payload),
        MessageType.ScrollInput => ScrollInputMessage.Decode(payload),
        MessageType.Control => ControlMessage.Decode(payload),
        MessageType.Log => LogMessage.Decode(payload),
        MessageType.Stats => StatsMessage.Decode(payload),
        MessageType.Handshake => HandshakeMessage.Decode(payload),
        MessageType.HandshakeAck => HandshakeAckMessage.Decode(payload),
        MessageType.Error => ErrorMessage.Decode(payload),
        _ => throw new ProtocolException($"Unknown message type 0x{(byte)type:X2}."),
    };
}
