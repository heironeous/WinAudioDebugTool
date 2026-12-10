namespace AudioDeviceDebugger.Services;

/// <summary>
/// Coalesces rapid per-device volume slider drags so COM writes happen at most once per <see cref="MinInterval"/>
/// while still applying single isolated edits immediately with zero latency.
/// </summary>
public sealed class VolumeWriteCoalescer
{
    private readonly TimeSpan _minInterval;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Action<string, float> _write;
    private readonly Dictionary<string, DateTimeOffset> _lastWriteAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, float> _pending = new(StringComparer.OrdinalIgnoreCase);

    public VolumeWriteCoalescer(
        TimeSpan minInterval,
        Action<string, float> write,
        Func<DateTimeOffset>? clock = null)
    {
        _minInterval = minInterval;
        _write = write;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public TimeSpan MinInterval => _minInterval;

    public bool HasPending => _pending.Count > 0;

    /// <summary>Submits a desired volume scalar (0..1) for <paramref name="deviceId"/>. Writes immediately if the device
    /// has not been written within <see cref="MinInterval"/>; otherwise stores the latest value for <see cref="FlushPending"/>.</summary>
    public bool Submit(string deviceId, float scalar)
    {
        var now = _clock();
        if (!_lastWriteAt.TryGetValue(deviceId, out var last) || now - last >= _minInterval)
        {
            _pending.Remove(deviceId);
            _lastWriteAt[deviceId] = now;
            _write(deviceId, scalar);
            return true;
        }

        _pending[deviceId] = scalar;
        return false;
    }

    /// <summary>Flushes any pending writes whose <see cref="MinInterval"/> has elapsed. Returns how many writes ran.</summary>
    public int FlushPending()
    {
        if (_pending.Count == 0) return 0;
        var now = _clock();
        int flushed = 0;
        foreach (var (deviceId, scalar) in _pending.ToList())
        {
            if (!_lastWriteAt.TryGetValue(deviceId, out var last) || now - last >= _minInterval)
            {
                _pending.Remove(deviceId);
                _lastWriteAt[deviceId] = now;
                _write(deviceId, scalar);
                flushed++;
            }
        }
        return flushed;
    }

    /// <summary>Forces an immediate flush for <paramref name="deviceId"/> if a write is pending.</summary>
    public bool Flush(string deviceId)
    {
        if (!_pending.Remove(deviceId, out float scalar)) return false;
        _lastWriteAt[deviceId] = _clock();
        _write(deviceId, scalar);
        return true;
    }

    /// <summary>Forces an immediate flush of all pending writes (e.g. on shutdown).</summary>
    public int FlushAll()
    {
        if (_pending.Count == 0) return 0;
        var now = _clock();
        int count = 0;
        foreach (var (deviceId, scalar) in _pending.ToList())
        {
            _pending.Remove(deviceId);
            _lastWriteAt[deviceId] = now;
            _write(deviceId, scalar);
            count++;
        }
        return count;
    }
}
