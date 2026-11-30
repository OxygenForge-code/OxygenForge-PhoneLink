using PhoneLink.Protocol;
using Xunit;

namespace PhoneLink.Protocol.Tests;

/// <summary>
/// Annex-B (what MediaCodec emits) to AVCC (what Media Foundation consumes).
/// The fixtures below are synthetic NAL units with realistic headers.
/// </summary>
public class H264AnnexBTests
{
    // NAL type 7 (SPS), 8 (PPS), 5 (IDR slice)
    private static readonly byte[] Sps = [0x67, 0x64, 0x00, 0x1F, 0xAC, 0xD9, 0x40, 0xA0, 0x2F, 0xF9, 0x70, 0x11, 0x00, 0x00, 0x03, 0x00, 0x01];
    private static readonly byte[] Pps = [0x68, 0xEB, 0xE3, 0xCB, 0x22, 0xC0];
    private static readonly byte[] Idr = [0x65, 0x88, 0x84, 0x00, 0x21, 0xFF];

    private static byte[] AnnexB(params byte[][] nals)
    {
        var ms = new MemoryStream();
        foreach (var nal in nals)
        {
            ms.Write([0x00, 0x00, 0x00, 0x01]);
            ms.Write(nal);
        }
        return ms.ToArray();
    }

    [Fact]
    public void Split_FindsAllNalUnits()
    {
        var data = AnnexB(Sps, Pps, Idr);
        var units = H264AnnexB.SplitNalUnits(data);
        Assert.Equal(3, units.Count);
        Assert.Equal(Sps.Length, units[0].Length);
        Assert.Equal(Pps.Length, units[1].Length);
        Assert.Equal(Idr.Length, units[2].Length);
        Assert.Equal(Sps[0], data[units[0].Offset]);
    }

    [Fact]
    public void Split_HandlesThreeByteStartCodes()
    {
        var data = new byte[] { 0x00, 0x00, 0x01, 0x65, 0xAA, 0x00, 0x00, 0x01, 0x41, 0xBB };
        var units = H264AnnexB.SplitNalUnits(data);
        Assert.Equal(2, units.Count);
        Assert.Equal(2, units[0].Length);
        Assert.Equal(2, units[1].Length);
    }

    [Fact]
    public void ToAvcc_PrependsBigEndianLengths()
    {
        var data = AnnexB(Sps, Pps, Idr);
        var avcc = H264AnnexB.ToAvcc(data);

        int offset = 0;
        foreach (var nal in new[] { Sps, Pps, Idr })
        {
            int length = (avcc[offset] << 24) | (avcc[offset + 1] << 16) | (avcc[offset + 2] << 8) | avcc[offset + 3];
            Assert.Equal(nal.Length, length);
            Assert.Equal(nal, avcc[(offset + 4)..(offset + 4 + length)]);
            offset += 4 + length;
        }
        Assert.Equal(avcc.Length, offset);
    }

    [Fact]
    public void ToAvcc_ThrowsWhenDestinationTooSmall()
    {
        var data = AnnexB(Sps, Pps, Idr);
        var tooSmall = new byte[4];
        Assert.Throws<ProtocolException>(() => H264AnnexB.ToAvcc(data, tooSmall));
    }

    [Fact]
    public void ExtractParameterSets_FindsSpsAndPps()
    {
        var ok = H264AnnexB.TryExtractParameterSets(AnnexB(Sps, Pps, Idr), out var sps, out var pps);
        Assert.True(ok);
        Assert.Equal(Sps, sps);
        Assert.Equal(Pps, pps);
    }

    [Fact]
    public void ExtractParameterSets_FailsWithoutSps()
    {
        Assert.False(H264AnnexB.TryExtractParameterSets(AnnexB(Idr), out _, out _));
    }

    [Fact]
    public void AvcDecoderConfigurationRecord_HasCorrectLayout()
    {
        var record = H264AnnexB.BuildAvcDecoderConfigurationRecord(Sps, Pps);

        Assert.Equal(1, record[0]);
        Assert.Equal(Sps[1], record[1]);
        Assert.Equal(Sps[2], record[2]);
        Assert.Equal(Sps[3], record[3]);
        Assert.Equal(0xFF, record[4]);              // lengthSizeMinusOne = 3
        Assert.Equal(0xE1, record[5]);              // one SPS
        Assert.Equal(Sps.Length, (record[6] << 8) | record[7]);
        Assert.Equal(Sps, record[8..(8 + Sps.Length)]);

        int p = 8 + Sps.Length;
        Assert.Equal(1, record[p]);
        Assert.Equal(Pps.Length, (record[p + 1] << 8) | record[p + 2]);
        Assert.Equal(Pps, record[(p + 3)..]);
        Assert.Equal(11 + Sps.Length + Pps.Length, record.Length);
    }

    [Fact]
    public void AvcDecoderConfigurationRecord_RejectsTinySps()
    {
        Assert.Throws<ProtocolException>(() =>
            H264AnnexB.BuildAvcDecoderConfigurationRecord(new byte[] { 0x67 }, Pps));
    }
}
