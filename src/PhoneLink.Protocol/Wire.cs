using System.Buffers.Binary;
using System.Text;

namespace PhoneLink.Protocol;

/// <summary>Append-only little-endian writer used for message payloads.</summary>
public sealed class PayloadWriter
{
    private byte[] _buffer;
    private int _length;

    public PayloadWriter(int capacity = 64) => _buffer = new byte[Math.Max(capacity, 16)];

    public int Length => _length;

    private Span<byte> Grow(int extra)
    {
        if (_length + extra > _buffer.Length)
        {
            int size = Math.Max(_buffer.Length * 2, _length + extra);
            Array.Resize(ref _buffer, size);
        }
        return _buffer.AsSpan(_length);
    }

    public PayloadWriter WriteByte(byte value) { Grow(1)[0] = value; _length += 1; return this; }
    public PayloadWriter WriteByte(bool value) => WriteByte(value ? (byte)1 : (byte)0);

    public PayloadWriter WriteUInt16(ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(Grow(2), value); _length += 2; return this;
    }

    public PayloadWriter WriteInt32(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(Grow(4), value); _length += 4; return this;
    }

    public PayloadWriter WriteUInt32(uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Grow(4), value); _length += 4; return this;
    }

    public PayloadWriter WriteInt64(long value)
    {
        BinaryPrimitives.WriteInt64LittleEndian(Grow(8), value); _length += 8; return this;
    }

    public PayloadWriter WriteSingle(float value) => WriteInt32(BitConverter.SingleToInt32Bits(value));

    public PayloadWriter WriteBytes(ReadOnlySpan<byte> value)
    {
        value.CopyTo(Grow(value.Length)); _length += value.Length; return this;
    }

    /// <summary>u16 byte-length prefix followed by UTF-8 bytes.</summary>
    public PayloadWriter WriteString(string? value)
    {
        ReadOnlySpan<byte> bytes = value is null ? default : Encoding.UTF8.GetBytes(value);
        if (bytes.Length > ushort.MaxValue) throw new ProtocolException("String too long for u16 length prefix.");
        WriteUInt16((ushort)bytes.Length);
        return WriteBytes(bytes);
    }

    public ReadOnlySpan<byte> Span => _buffer.AsSpan(0, _length);
    public byte[] ToArray() => _buffer.AsSpan(0, _length).ToArray();
}

/// <summary>Bounds-checked little-endian reader over a message payload.</summary>
public ref struct PayloadReader
{
    private readonly ReadOnlySpan<byte> _span;
    private int _pos;

    public PayloadReader(ReadOnlySpan<byte> span)
    {
        _span = span;
        _pos = 0;
    }

    public int Remaining => _span.Length - _pos;

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _pos + count > _span.Length)
            throw new ProtocolException($"Payload underflow: need {count} byte(s) at offset {_pos}, {Remaining} left.");
        var slice = _span.Slice(_pos, count);
        _pos += count;
        return slice;
    }

    public byte ReadByte() => Take(1)[0];
    public bool ReadBool() => ReadByte() != 0;
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(8));
    public float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());
    public ReadOnlySpan<byte> ReadBytes(int count) => Take(count);
    public ReadOnlySpan<byte> ReadRemaining() => Take(Remaining);

    public string ReadString()
    {
        int len = ReadUInt16();
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(Take(len));
    }
}
