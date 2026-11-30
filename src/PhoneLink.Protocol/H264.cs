namespace PhoneLink.Protocol;

/// <summary>
/// Annex-B (Android MediaCodec output) to AVCC (Media Foundation input) conversion.
/// MediaCodec emits 00 00 01 / 00 00 00 01 start codes; Media Foundation's H.264 decoder
/// requires 4-byte big-endian NAL length prefixes plus an AVCDecoderConfigurationRecord.
/// </summary>
public static class H264AnnexB
{
    /// <summary>Enumerates NAL unit ranges (excluding the start code) inside an Annex-B buffer.</summary>
    public static List<(int Offset, int Length)> SplitNalUnits(ReadOnlySpan<byte> annexB)
    {
        var result = new List<(int, int)>();
        int i = 0;
        int currentStart = -1;
        while (i + 2 < annexB.Length)
        {
            if (annexB[i] == 0 && annexB[i + 1] == 0 && annexB[i + 2] == 1)
            {
                int nalStart = i + 3;
                if (currentStart >= 0)
                {
                    int end = i;
                    while (end > currentStart && annexB[end - 1] == 0) end--;
                    if (end > currentStart) result.Add((currentStart, end - currentStart));
                }
                currentStart = nalStart;
                i = nalStart;
                continue;
            }
            i++;
        }
        if (currentStart >= 0)
        {
            int end = annexB.Length;
            while (end > currentStart && annexB[end - 1] == 0) end--;
            if (end > currentStart) result.Add((currentStart, end - currentStart));
        }
        return result;
    }

    /// <summary>Converts one Annex-B access unit to AVCC. Returns the number of bytes written.</summary>
    public static int ToAvcc(ReadOnlySpan<byte> annexB, Span<byte> destination)
    {
        int written = 0;
        foreach (var (offset, length) in SplitNalUnits(annexB))
        {
            if (written + 4 + length > destination.Length)
                throw new ProtocolException("Destination buffer too small for AVCC conversion.");
            destination[written] = (byte)(length >> 24);
            destination[written + 1] = (byte)(length >> 16);
            destination[written + 2] = (byte)(length >> 8);
            destination[written + 3] = (byte)length;
            annexB.Slice(offset, length).CopyTo(destination.Slice(written + 4));
            written += 4 + length;
        }
        return written;
    }

    public static byte[] ToAvcc(ReadOnlySpan<byte> annexB)
    {
        var buffer = new byte[annexB.Length + 4 * Math.Max(1, SplitNalUnits(annexB).Count)];
        int n = ToAvcc(annexB, buffer);
        return buffer.AsSpan(0, n).ToArray();
    }

    public static bool TryExtractParameterSets(ReadOnlySpan<byte> annexB, out byte[] sps, out byte[] pps)
    {
        sps = [];
        pps = [];
        bool haveSps = false, havePps = false;
        foreach (var (offset, length) in SplitNalUnits(annexB))
        {
            if (length == 0) continue;
            int nalType = annexB[offset] & 0x1F;
            if (nalType == 7 && !haveSps)
            {
                sps = annexB.Slice(offset, length).ToArray();
                haveSps = true;
            }
            else if (nalType == 8 && !havePps)
            {
                pps = annexB.Slice(offset, length).ToArray();
                havePps = true;
            }
        }
        return haveSps && havePps;
    }

    /// <summary>Builds the AVCDecoderConfigurationRecord (ISO/IEC 14496-15 §5.2.4.1.1).</summary>
    public static byte[] BuildAvcDecoderConfigurationRecord(ReadOnlySpan<byte> sps, ReadOnlySpan<byte> pps)
    {
        if (sps.Length < 4) throw new ProtocolException("SPS too short to build AVCC record.");
        var record = new byte[11 + sps.Length + pps.Length];
        record[0] = 1;                                  // configurationVersion
        record[1] = sps[1];                             // AVCProfileIndication
        record[2] = sps[2];                             // profile_compatibility
        record[3] = sps[3];                             // AVCLevelIndication
        record[4] = 0xFF;                               // 6 bits reserved + lengthSizeMinusOne = 3
        record[5] = 0xE1;                               // 3 bits reserved + numOfSequenceParameterSets = 1
        record[6] = (byte)(sps.Length >> 8);
        record[7] = (byte)sps.Length;
        sps.CopyTo(record.AsSpan(8));
        int p = 8 + sps.Length;
        record[p] = 1;                                  // numOfPictureParameterSets
        record[p + 1] = (byte)(pps.Length >> 8);
        record[p + 2] = (byte)pps.Length;
        pps.CopyTo(record.AsSpan(p + 3));
        return record;
    }
}
