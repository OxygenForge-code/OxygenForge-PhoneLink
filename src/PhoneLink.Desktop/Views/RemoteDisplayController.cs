using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PhoneLink.Core;
using PhoneLink.Desktop.Video;
using PhoneLink.Protocol;

namespace PhoneLink.Desktop.Views;

/// <summary>
/// Bridges the session's video queue to a WPF bitmap and turns mouse/keyboard input into
/// protocol messages. Rendering and decoding are decoupled by a two-buffer hand-off, so a slow
/// UI frame drops a frame instead of growing latency.
/// </summary>
public sealed class RemoteDisplayController : IDisposable
{
    private readonly PhoneLinkSession _session;
    private readonly Dispatcher _dispatcher;
    private readonly H264VideoDecoder _decoder;
    private readonly MouseGestureTracker _mouse = new();

    private byte[] _bufferA = [];
    private byte[] _bufferB = [];
    private int _uiBusy;
    private int _renderedFrames;
    private CancellationTokenSource? _cts;
    private Task? _decodeLoop;

    private WriteableBitmap? _bitmap;
    private int _frameWidth;
    private int _frameHeight;
    private int _packets;
    private int _decoded;

    public RemoteDisplayController(PhoneLinkSession session, Dispatcher dispatcher, Action<string> log)
    {
        _session = session;
        _dispatcher = dispatcher;
        _decoder = new H264VideoDecoder(log);
        _decoder.FrameDecoded += OnFrameDecoded;
        Log = log;
    }

    public Action<string> Log { get; }

    public ImageSource? ImageSource => _bitmap;

    /// <summary>Raised on the UI thread whenever the bitmap changes size or content.</summary>
    public event Action? FrameRendered;

    public int RenderedFrames => Volatile.Read(ref _renderedFrames);

    public (int Width, int Height) DeviceSize =>
        _session.DeviceInfo is { } info ? (info.Width, info.Height) : (0, 0);

    public (int Width, int Height) FrameSize => (_frameWidth, _frameHeight);

    public bool HoverEnabled { get; set; } = true;
    public double ScrollSensitivity { get; set; } = 1.0;

    public void Start()
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _decodeLoop = Task.Run(() => DecodeLoop(token), token);
        _ = Task.Run(async () =>
        {
            // Without this the UI just sits there, and "no picture" has no cause attached.
            await Task.Delay(TimeSpan.FromSeconds(6), token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            int packets = Volatile.Read(ref _packets);
            int decoded = Volatile.Read(ref _decoded);
            if (packets == 0)
                Log("No video packets after 6s: the phone is not producing frames (capture or encoder), not the decoder.");
            else if (decoded == 0)
                Log($"Received {packets} video packets but decoded no frame: the Windows decoder rejected the stream.");
            else
                Log($"Streaming: {packets} packets, {decoded} frames decoded.");
        }, token);
    }

    private void DecodeLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var frame = _session.VideoFrames.Take(500, token);
            if (frame is null)
            {
                if (token.IsCancellationRequested) break;
                continue;
            }

            try
            {
                if (Interlocked.Increment(ref _packets) == 1)
                    Log($"First video packet received ({frame.Payload.Length} bytes, flags {frame.Flags})");

                // The codec-config packet carries SPS/PPS and produces no picture.
                bool isConfig = frame.Flags.HasFlag(FrameFlags.CodecConfig);
                var payload = frame.Payload.Span;

                if (payload.Length >= 16 && !isConfig)
                {
                    long pts = BitConverter.ToInt64(payload[..8]);
                    int dataLength = (int)BitConverter.ToUInt32(payload.Slice(12, 4));
                    if (dataLength > 0 && 16 + dataLength <= payload.Length)
                        _decoder.Submit(payload.Slice(16, dataLength), pts, isCodecConfig: false);
                }
                else if (isConfig && payload.Length > 16)
                {
                    _decoder.Submit(payload[16..], 0, isCodecConfig: true);
                }
            }
            catch (Exception ex)
            {
                Log($"Decode error: {ex.Message}");
            }
            finally
            {
                frame.Dispose();
            }
        }
    }

    private void OnFrameDecoded(VideoFrameData frame)
    {
        if (Interlocked.Increment(ref _decoded) == 1)
            Log($"First frame decoded: {frame.Width}x{frame.Height}");
        // Drop the frame when the UI is still presenting the previous one: keeps latency flat.
        if (Interlocked.CompareExchange(ref _uiBusy, 1, 0) != 0) return;

        var presented = frame.Bgra;
        _decoder.OutputBuffer = ReferenceEquals(presented, _bufferA) ? _bufferB : _bufferA;

        _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            try
            {
                Present(presented, frame.Width, frame.Height);
            }
            catch (Exception ex)
            {
                Log($"Render error: {ex.Message}");
            }
            finally
            {
                Volatile.Write(ref _uiBusy, 0);
            }
        }));
    }

    private void Present(byte[] bgra, int width, int height)
    {
        if (_bitmap is null || _frameWidth != width || _frameHeight != height)
        {
            _frameWidth = width;
            _frameHeight = height;
            _bufferA = new byte[width * height * 4];
            _bufferB = new byte[width * height * 4];
            _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
            _decoder.OutputBuffer = _bufferA;
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, width, height), bgra, width * 4, 0);
        Interlocked.Increment(ref _renderedFrames);
        FrameRendered?.Invoke();
    }

    // ---------------------------------------------------------------------
    // Input
    // ---------------------------------------------------------------------

    public void PointerDown(int deviceX, int deviceY) =>
        _session.Send(_mouse.OnDown(deviceX, deviceY));

    public void PointerUp(int deviceX, int deviceY) =>
        _session.Send(_mouse.OnUp(deviceX, deviceY));

    public void PointerMoved(int deviceX, int deviceY)
    {
        var message = _mouse.OnMove(deviceX, deviceY, HoverEnabled);
        if (message is not null) _session.Send(message);
    }

    public void PointerCancelled()
    {
        var cancel = _mouse.OnCancel();
        if (cancel is not null) _session.Send(cancel);
    }

    public void Scroll(int deviceX, int deviceY, double horizontalNotches, double verticalNotches) =>
        _session.Send(InputMapper.Scroll(deviceX, deviceY, horizontalNotches, verticalNotches, ScrollSensitivity));

    public void SendKey(int virtualKey, bool isDown, bool shift, bool ctrl, bool alt)
    {
        int meta = InputMapper.MetaStateFromModifiers(shift, ctrl, alt, false);
        var message = InputMapper.CreateKey(virtualKey, isDown, meta);
        if (message is not null) _session.Send(message);
    }

    public void SendText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _session.Send(new TextInputMessage(text));
    }

    public void SendControl(ControlCommand command) => _session.Send(new ControlMessage(command));

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _decodeLoop?.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _decoder.FrameDecoded -= OnFrameDecoded;
        _decoder.Dispose();
        _cts?.Dispose();
    }
}
