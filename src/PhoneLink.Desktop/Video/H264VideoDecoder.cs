using System.Runtime.InteropServices;
using PhoneLink.Protocol;

namespace PhoneLink.Desktop.Video;

/// <summary>One decoded frame as BGRA32, ready for a WriteableBitmap.</summary>
public sealed record VideoFrameData(int Width, int Height, byte[] Bgra, int Stride, long PresentationTimeUs);

/// <summary>
/// H.264 decoder built on the Windows Media Foundation H.264 decoder MFT.
/// Input is Annex-B (straight from Android MediaCodec); it is converted to AVCC here.
/// Decoding runs on the GPU/CPU through the in-box decoder, so the app ships no codec.
/// </summary>
public sealed class H264VideoDecoder : IDisposable
{
    private readonly Action<string> _log;
    private readonly object _gate = new();

    private IMFTransform? _transform;
    private int _width;
    private int _height;
    private int _stride;
    private bool _configured;
    private bool _streaming;
    private bool _disposed;

    private static int _mfRefCount;
    private static readonly object MfGate = new();

    public H264VideoDecoder(Action<string> log)
    {
        _log = log;
        EnsureMediaFoundation();
    }

    public event Action<VideoFrameData>? FrameDecoded;

    /// <summary>
    /// Optional caller-owned BGRA buffer. When set, frames are converted straight into it so the
    /// caller can double-buffer without an extra copy per frame.
    /// </summary>
    public byte[]? OutputBuffer { get; set; }

    public int Width => _width;
    public int Height => _height;
    public long FramesDecoded { get; private set; }
    public string DecoderName { get; private set; } = "Media Foundation H.264 decoder";

    private static void EnsureMediaFoundation()
    {
        lock (MfGate)
        {
            if (_mfRefCount++ > 0) return;
            int hr = Mf.MFStartup(Mf.MF_VERSION, 0);
            if (hr < 0) throw new InvalidOperationException($"MFStartup failed: {Mf.Describe(hr)}");
        }
    }

    /// <summary>
    /// Feeds one access unit. Codec-config packets (SPS/PPS) configure the decoder and produce
    /// no image; everything else is decoded and raised through <see cref="FrameDecoded"/>.
    /// </summary>
    public void Submit(ReadOnlySpan<byte> annexB, long presentationTimeUs, bool isCodecConfig)
    {
        lock (_gate)
        {
            if (_disposed || annexB.Length == 0) return;

            if (isCodecConfig || !_configured)
            {
                if (!H264AnnexB.TryExtractParameterSets(annexB, out var sps, out var pps))
                {
                    _log("Decoder: parameter sets missing, waiting for the next key frame.");
                    return;
                }
                Configure(H264AnnexB.BuildAvcDecoderConfigurationRecord(sps, pps));
            }

            var avcc = H264AnnexB.ToAvcc(annexB);
            if (avcc.Length == 0) return;

            int hr = PushSample(avcc, presentationTimeUs);
            if (hr < 0)
            {
                // The decoder was full: drain, then retry once. This is the normal path when
                // frames arrive faster than they decode.
                DrainOutput();
                hr = PushSample(avcc, presentationTimeUs);
                if (hr < 0) _log($"Decoder: ProcessInput failed {Mf.Describe(hr)}");
            }

            DrainOutput();
        }
    }

    private void Configure(byte[] avccRecord)
    {
        try
        {
            var transform = CreateTransform();
            _transform = transform;

            var inputType = CreateInputType(avccRecord);
            int hr = transform.SetInputType(0, inputType, 0);
            if (hr < 0)
                throw new InvalidOperationException($"SetInputType(H264) failed: {Mf.Describe(hr)}");

            SelectOutputType(transform);

            hr = transform.ProcessMessage(Mf.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, IntPtr.Zero);
            if (hr < 0) _log($"Decoder: BEGIN_STREAMING returned {Mf.Describe(hr)}");
            hr = transform.ProcessMessage(Mf.MFT_MESSAGE_NOTIFY_START_OF_STREAM, IntPtr.Zero);
            if (hr < 0) _log($"Decoder: START_OF_STREAM returned {Mf.Describe(hr)}");

            _streaming = true;
            _configured = true;
            _log($"Video decoder: Media Foundation H.264 ({_width}x{_height})");
        }
        catch (Exception ex)
        {
            _configured = false;
            _log($"Decoder configuration failed: {ex.Message}");
            throw;
        }
    }

    private static IMFMediaType CreateInputType(byte[] avccRecord)
    {
        int hr = Mf.MFCreateMediaType(out var type);
        if (hr < 0) throw new InvalidOperationException($"MFCreateMediaType failed: {Mf.Describe(hr)}");

        var key = Mf.MF_MT_MAJOR_TYPE;
        var value = Mf.MFMediaType_Video;
        type.SetGUID(ref key, ref value);
        key = Mf.MF_MT_SUBTYPE;
        value = Mf.MFVideoFormat_H264;
        type.SetGUID(ref key, ref value);

        key = Mf.MF_MT_INTERLACE_MODE;
        type.SetUINT32(ref key, 2); // MFVideoInterlace_Progressive

        key = Mf.MF_MT_MPEG_SEQUENCE_HEADER;
        type.SetBlob(ref key, avccRecord, (uint)avccRecord.Length);
        return type;
    }

    private void SelectOutputType(IMFTransform transform)
    {
        for (uint i = 0; i < 32; i++)
        {
            int hr = transform.GetOutputAvailableType(0, i, out var type);
            if (hr == Mf.MF_E_NO_MORE_TYPES) break;
            if (hr < 0) break;

            var key = Mf.MF_MT_SUBTYPE;
            if (type.GetGUID(ref key, out var subtype) < 0) continue;
            if (subtype != Mf.MFVideoFormat_NV12) continue;

            hr = transform.SetOutputType(0, type, 0);
            if (hr < 0)
            {
                _log($"Decoder: SetOutputType(NV12) failed {Mf.Describe(hr)}");
                continue;
            }

            var sizeKey = Mf.MF_MT_FRAME_SIZE;
            if (type.GetUINT64(ref sizeKey, out ulong packed) >= 0)
            {
                _width = (int)(packed >> 32);
                _height = (int)(packed & 0xFFFFFFFF);
            }

            var strideKey = Mf.MF_MT_DEFAULT_STRIDE;
            _stride = type.GetUINT32(ref strideKey, out uint stride) >= 0 && stride > 0
                ? (int)stride
                : _width;

            if (_width <= 0 || _height <= 0)
                throw new InvalidOperationException("Decoder reported an unusable frame size.");

            return;
        }

        throw new InvalidOperationException("The H.264 decoder offers no NV12 output type.");
    }

    private int PushSample(byte[] avcc, long presentationTimeUs)
    {
        var transform = _transform ?? throw new InvalidOperationException("Decoder is not configured.");

        int hr = Mf.MFCreateMemoryBuffer(avcc.Length, out var buffer);
        if (hr < 0) return hr;

        hr = buffer.Lock(out IntPtr ptr, out _, out _);
        if (hr < 0) return hr;
        Marshal.Copy(avcc, 0, ptr, avcc.Length);
        buffer.Unlock();
        buffer.SetCurrentLength((uint)avcc.Length);

        hr = Mf.MFCreateSample(out var sample);
        if (hr < 0) return hr;
        sample.AddBuffer(buffer);
        sample.SetSampleTime(presentationTimeUs);
        sample.SetSampleDuration(16_667);

        var cleanPoint = Mf.MFSampleExtension_CleanPoint;
        sample.SetUINT32(ref cleanPoint, 1);

        return transform.ProcessInput(0, sample, 0);
    }

    private void DrainOutput()
    {
        var transform = _transform;
        if (transform is null || !_streaming) return;

        int hr = transform.GetOutputStreamInfo(0, out var info);
        if (hr < 0) return;

        bool decoderProvidesSamples = (info.dwFlags & (Mf.MFT_OUTPUT_STREAM_PROVIDES_SAMPLES | Mf.MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES)) != 0;
        uint bufferSize = info.cbSize > 0 ? info.cbSize : (uint)(_width * _height * 3 / 2);

        for (int guard = 0; guard < 16; guard++)
        {
            var buffers = new Mf.MftOutputDataBuffer[1];
            IMFSample? ownSample = null;

            if (!decoderProvidesSamples)
            {
                if (Mf.MFCreateMemoryBuffer((int)bufferSize, out var outBuffer) < 0) return;
                if (Mf.MFCreateSample(out ownSample) < 0) return;
                ownSample.AddBuffer(outBuffer);
                buffers[0].pSample = Marshal.GetIUnknownForObject(ownSample);
            }

            uint status = 0;
            try
            {
                hr = transform.ProcessOutput(0, 1, buffers, out status);
            }
            finally
            {
                if (buffers[0].pSample != IntPtr.Zero) Marshal.Release(buffers[0].pSample);
            }

            if (hr == Mf.MF_E_TRANSFORM_NEED_MORE_INPUT) return;
            if (hr == Mf.MF_E_TRANSFORM_STREAM_CHANGE)
            {
                SelectOutputType(transform);
                continue;
            }
            if (hr < 0) return;

            var produced = ownSample;
            if (produced is null && buffers[0].pSample != IntPtr.Zero)
            {
                var unknown = Marshal.GetObjectForIUnknown(buffers[0].pSample);
                produced = unknown as IMFSample;
            }
            if (produced is null) return;

            Convert(produced);
            if ((status & Mf.MFT_OUTPUT_DATA_BUFFER_INCOMPLETE) != 0) continue;
        }
    }

    private void Convert(IMFSample sample)
    {
        if (sample.ConvertToContiguousBuffer(out var buffer) < 0) return;
        if (buffer.Lock(out IntPtr basePtr, out _, out uint currentLength) < 0) return;

        try
        {
            int stride = _stride > 0 ? _stride : _width;
            int needed = stride * _height * 3 / 2;
            if (currentLength < needed && currentLength < _width * _height * 3 / 2)
            {
                _log($"Decoder: output buffer too small ({currentLength} bytes).");
                return;
            }

            var target = OutputBuffer;
            if (target is null || target.Length < _width * _height * 4)
            {
                target = new byte[_width * _height * 4];
                OutputBuffer = target;
            }

            Nv12Converter.ToBgra(basePtr, stride, _width, _height, target);
            FramesDecoded++;
            FrameDecoded?.Invoke(new VideoFrameData(_width, _height, target, _width * 4, 0));
        }
        finally
        {
            buffer.Unlock();
        }
    }

    private static IMFTransform CreateTransform()
    {
        var clsid = Mf.CLSID_CMSH264DecoderMFT;
        var iid = typeof(IMFTransform).GUID;
        int hr = Mf.CoCreateInstance(ref clsid, IntPtr.Zero, Mf.CLSCTX_INPROC_SERVER, ref iid, out object instance);
        if (hr < 0) throw new InvalidOperationException($"CoCreateInstance(H264 decoder) failed: {Mf.Describe(hr)}");
        return (IMFTransform)instance;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;

            if (_transform is not null)
            {
                if (_streaming)
                {
                    _transform.ProcessMessage(Mf.MFT_MESSAGE_NOTIFY_END_STREAMING, IntPtr.Zero);
                }
                if (Marshal.IsComObject(_transform)) Marshal.ReleaseComObject(_transform);
                _transform = null;
            }

            lock (MfGate)
            {
                if (--_mfRefCount == 0) Mf.MFShutdown();
            }
        }
    }
}
