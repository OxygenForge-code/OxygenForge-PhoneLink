using PhoneLink.Protocol;

namespace PhoneLink.Core;

/// <summary>
/// Bounded hand-off queue between the socket reader and the decoder.
///
/// Two rules keep latency flat without breaking the decoder:
///  * when the queue is full the oldest frame is evicted (never the newest);
///  * a key frame is never evicted while a non-key frame is queued, because losing one stalls
///    decoding until the next key frame, and an arriving key frame clears the whole backlog.
/// </summary>
public sealed class VideoFrameQueue : IDisposable
{
    private readonly List<ProtocolFrame> _queue = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _available = new(0);
    private readonly int _capacity;
    private bool _disposed;
    private long _dropped;

    public VideoFrameQueue(int capacity = 3) => _capacity = Math.Max(1, capacity);

    public int Count
    {
        get { lock (_lock) return _queue.Count; }
    }

    public long DroppedFrames => Interlocked.Read(ref _dropped);

    public void Post(ProtocolFrame frame)
    {
        var evicted = new List<ProtocolFrame>();

        lock (_lock)
        {
            if (_disposed)
            {
                frame.Dispose();
                return;
            }

            if (frame.Flags.HasFlag(FrameFlags.KeyFrame))
            {
                evicted.AddRange(_queue);
                _queue.Clear();
            }

            while (_queue.Count >= _capacity)
            {
                int victim = _queue.FindIndex(f => !f.Flags.HasFlag(FrameFlags.KeyFrame));
                if (victim < 0) victim = 0;
                evicted.Add(_queue[victim]);
                _queue.RemoveAt(victim);
            }

            _queue.Add(frame);
        }

        foreach (var item in evicted)
        {
            _available.Wait(0);
            Interlocked.Increment(ref _dropped);
            item.Dispose();
        }
        _available.Release();
    }

    /// <summary>Waits for the next frame. Returns null on timeout or when disposed.</summary>
    public ProtocolFrame? Take(int timeoutMs, CancellationToken ct = default)
    {
        try
        {
            if (!_available.Wait(timeoutMs, ct)) return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        lock (_lock)
        {
            if (_queue.Count == 0) return null;
            var frame = _queue[0];
            _queue.RemoveAt(0);
            return frame;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var frame in _queue)
            {
                _available.Wait(0);
                frame.Dispose();
            }
            _queue.Clear();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (var frame in _queue) frame.Dispose();
            _queue.Clear();
        }
        _available.Dispose();
    }
}
