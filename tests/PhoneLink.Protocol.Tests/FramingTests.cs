using System.Buffers.Binary;
using PhoneLink.Protocol;
using Xunit;

namespace PhoneLink.Protocol.Tests;

public class FramingTests
{
    [Fact]
    public void Header_IsEightBytesLittleEndian()
    {
        Span<byte> header = stackalloc byte[ProtocolConstants.HeaderSize];
        Framing.WriteHeader(header, MessageType.VideoPacket, FrameFlags.KeyFrame, 0x01020304);

        Assert.Equal(0x4C, header[0]);
        Assert.Equal(0x50, header[1]);
        Assert.Equal(0x02, header[2]);
        Assert.Equal(0x01, header[3]);
        Assert.Equal(0x01020304u, BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
    }

    [Fact]
    public async Task Reader_ReturnsNullOnCleanEof()
    {
        using var stream = new MemoryStream();
        Assert.Null(await Framing.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task Reader_RejectsBadMagic()
    {
        var bytes = new byte[] { 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00 };
        using var stream = new MemoryStream(bytes);
        var ex = await Assert.ThrowsAsync<ProtocolException>(async () =>
            await Framing.ReadAsync(stream, CancellationToken.None));
        Assert.Contains("magic", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Reader_RejectsOversizedPayload()
    {
        var header = new byte[ProtocolConstants.HeaderSize];
        Framing.WriteHeader(header, MessageType.VideoPacket, FrameFlags.None, ProtocolConstants.MaxPayloadSize + 1);
        using var stream = new MemoryStream(header);
        var ex = await Assert.ThrowsAsync<ProtocolException>(async () =>
            await Framing.ReadAsync(stream, CancellationToken.None));
        Assert.Contains("exceeds limit", ex.Message);
    }

    [Fact]
    public async Task Reader_RejectsTruncatedPayload()
    {
        var frame = Framing.Encode(new TextInputMessage("abcdefgh"));
        using var stream = new MemoryStream(frame.AsSpan(0, frame.Length - 3).ToArray());
        var ex = await Assert.ThrowsAsync<ProtocolException>(async () =>
            await Framing.ReadAsync(stream, CancellationToken.None));
        Assert.Contains("Truncated", ex.Message);
    }

    [Fact]
    public async Task Reader_HandlesPayloadSplitAcrossReads()
    {
        var frame = Framing.Encode(new TextInputMessage("split reads"));
        using var slow = new DribbleStream(frame, chunkSize: 3);
        var read = await Framing.ReadAsync(slow, CancellationToken.None);
        Assert.NotNull(read);
        Assert.Equal("split reads", TextInputMessage.Decode(read!.Payload.Span).Text);
        read.Dispose();
    }

    [Fact]
    public void Writer_GrowsBeyondInitialCapacity()
    {
        var writer = new PayloadWriter(1);
        var text = new string('x', 5000);
        writer.WriteString(text);
        Assert.Equal(text, new PayloadReader(writer.Span).ReadString());
    }

    [Fact]
    public void Reader_ThrowsOnUnderflow()
    {
        var payload = new byte[] { 0x01, 0x02 };
        Assert.Throws<ProtocolException>(() =>
        {
            var reader = new PayloadReader(payload);
            reader.ReadInt32();
        });
    }

    private sealed class DribbleStream(byte[] data, int chunkSize) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(chunkSize, count), data.Length - _position);
            if (n <= 0) return 0;
            Array.Copy(data, _position, buffer, offset, n);
            _position += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            int n = Math.Min(Math.Min(chunkSize, buffer.Length), data.Length - _position);
            if (n <= 0) return ValueTask.FromResult(0);
            data.AsSpan(_position, n).CopyTo(buffer.Span);
            _position += n;
            return ValueTask.FromResult(n);
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
