namespace PhoneLink.Desktop.Video;

/// <summary>
/// NV12 (what the decoder MFT emits) to BGRA32 (what WPF renders) conversion.
/// Single pass, no intermediate copies, integer BT.601 maths.
/// </summary>
internal static class Nv12Converter
{
    public static unsafe void ToBgra(IntPtr nv12, int stride, int width, int height, byte[] destination)
    {
        if (destination.Length < width * height * 4)
            throw new ArgumentException("Destination buffer is too small for BGRA output.", nameof(destination));

        byte* basePtr = (byte*)nv12;
        byte* yPlane = basePtr;
        byte* uvPlane = basePtr + (long)stride * height;

        fixed (byte* dstStart = destination)
        {
            byte* dst = dstStart;
            for (int y = 0; y < height; y++)
            {
                byte* yRow = yPlane + (long)y * stride;
                byte* uvRow = uvPlane + (long)(y >> 1) * stride;

                for (int x = 0; x < width; x++)
                {
                    int c = yRow[x] - 16;
                    if (c < 0) c = 0;
                    int d = uvRow[(x >> 1) << 1] - 128;
                    int e = uvRow[((x >> 1) << 1) + 1] - 128;

                    int r = (298 * c + 409 * e + 128) >> 8;
                    int g = (298 * c - 100 * d - 208 * e + 128) >> 8;
                    int b = (298 * c + 516 * d + 128) >> 8;

                    dst[0] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b);
                    dst[1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g);
                    dst[2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
                    dst[3] = 255;
                    dst += 4;
                }
            }
        }
    }

    /// <summary>Used by tests to validate the colour maths without a decoder.</summary>
    public static unsafe void ToBgra(ReadOnlySpan<byte> nv12, int stride, int width, int height, byte[] destination)
    {
        fixed (byte* ptr = nv12)
        {
            ToBgra((IntPtr)ptr, stride, width, height, destination);
        }
    }
}
