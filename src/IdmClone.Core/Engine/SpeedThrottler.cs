using System.Diagnostics;

namespace IdmClone.Core.Engine;

/// <summary>
/// Thread-safe token bucket rate limiter supporting dynamic runtime updates.
/// </summary>
public sealed class SpeedThrottler
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _bytesPerSecond;
    private double _availableTokens;
    private long _lastTimestamp = Stopwatch.GetTimestamp();

    public SpeedThrottler(long? bytesPerSecond = null)
    {
        SetLimit(bytesPerSecond);
    }

    public long? BytesPerSecond
    {
        get
        {
            long val = Volatile.Read(ref _bytesPerSecond);
            return val > 0 ? val : null;
        }
        set => SetLimit(value);
    }

    public void SetLimit(long? bytesPerSecond)
    {
        long normalized = bytesPerSecond is > 0 ? bytesPerSecond.Value : 0;
        Volatile.Write(ref _bytesPerSecond, normalized);
    }

    public async ValueTask ThrottleAsync(int byteCount, CancellationToken ct)
    {
        if (byteCount <= 0)
            return;

        long limit = Volatile.Read(ref _bytesPerSecond);
        if (limit <= 0)
            return;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                limit = Volatile.Read(ref _bytesPerSecond);
                if (limit <= 0)
                    return;

                long now = Stopwatch.GetTimestamp();
                double elapsedSec = (double)(now - _lastTimestamp) / Stopwatch.Frequency;
                _lastTimestamp = now;

                double rate = limit;
                // Keep burst cap tight (max 250ms worth of data, min 16KB) so short transfers obey limits accurately
                double maxBurst = Math.Max(16_384.0, rate * 0.25);
                _availableTokens = Math.Min(maxBurst, _availableTokens + elapsedSec * rate);

                double needed = Math.Min(byteCount, maxBurst);
                if (_availableTokens >= needed)
                {
                    _availableTokens -= byteCount;
                    return;
                }

                double deficit = needed - _availableTokens;
                int waitMs = Math.Clamp((int)Math.Ceiling(deficit / rate * 1000.0), 5, 500);
                await Task.Delay(waitMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
