namespace GearDeck.Core.Services;

public sealed record PollingRateStats(
    double CurrentHz,
    double PeakHz,
    double AverageHz,
    double AvgIntervalMs,
    double JitterMs,
    int SampleCount,
    IReadOnlyList<double> RecentHzHistory);

/// <summary>鼠标真实回报率与抖动测试分析器（基于毫秒级事件时间戳）。</summary>
public sealed class PollingRateAnalyzer
{
    private readonly Queue<double> _sampleTimesMs = new();
    private readonly Queue<double> _recentIntervalsMs = new();
    private readonly List<double> _hzHistory = new();
    private double? _lastTimeMs;
    private double _peakHz;

    public void Reset()
    {
        _sampleTimesMs.Clear();
        _recentIntervalsMs.Clear();
        _hzHistory.Clear();
        _lastTimeMs = null;
        _peakHz = 0;
    }

    public PollingRateStats RecordSample(double timestampMs)
    {
        if (_lastTimeMs is { } prev)
        {
            double delta = timestampMs - prev;
            if (delta is > 0.05 and < 500.0)
            {
                _recentIntervalsMs.Enqueue(delta);
                while (_recentIntervalsMs.Count > 240)
                    _recentIntervalsMs.Dequeue();

                double instHz = Math.Min(16000.0, 1000.0 / delta);
                _hzHistory.Add(instHz);
                if (_hzHistory.Count > 120)
                    _hzHistory.RemoveAt(0);
            }
            else if (delta >= 500.0)
            {
                _sampleTimesMs.Clear();
            }
        }
        _lastTimeMs = timestampMs;

        _sampleTimesMs.Enqueue(timestampMs);
        while (_sampleTimesMs.Count > 1 && timestampMs - _sampleTimesMs.Peek() > 1000.0)
            _sampleTimesMs.Dequeue();

        double windowHz = 0;
        if (_sampleTimesMs.Count >= 4)
        {
            double spanMs = timestampMs - _sampleTimesMs.Peek();
            if (spanMs >= 100.0)
                windowHz = (_sampleTimesMs.Count - 1) * 1000.0 / spanMs;
        }
        else if (_recentIntervalsMs.Count > 0)
        {
            windowHz = 1000.0 / _recentIntervalsMs.Average();
        }

        if (windowHz > _peakHz)
            _peakHz = windowHz;

        double avgInterval = _recentIntervalsMs.Count > 0 ? _recentIntervalsMs.Average() : 0;
        double avgHz = avgInterval > 0 ? 1000.0 / avgInterval : 0;
        double jitter = ComputeStdDev(_recentIntervalsMs, avgInterval);

        return new PollingRateStats(
            Math.Round(windowHz, 0),
            Math.Round(_peakHz, 0),
            Math.Round(avgHz, 0),
            Math.Round(avgInterval, 3),
            Math.Round(jitter, 3),
            _recentIntervalsMs.Count,
            _hzHistory.ToArray());
    }

    private static double ComputeStdDev(IEnumerable<double> values, double mean)
    {
        int count = 0;
        double sumSq = 0;
        foreach (double v in values)
        {
            double d = v - mean;
            sumSq += d * d;
            count++;
        }
        return count > 1 ? Math.Sqrt(sumSq / count) : 0;
    }
}

public sealed record DoubleClickButtonStats(
    string ButtonName,
    int TotalClicks,
    int SuspectedDoubleClicks,
    double? LastIntervalMs,
    double? MinIntervalMs);

/// <summary>鼠标微动双击故障检测器：统计按下的最短时间间隔及低于阈值的异常双击次数。</summary>
public sealed class DoubleClickAnalyzer
{
    public const double DefaultDoubleClickThresholdMs = 80.0;

    private sealed class ButtonTrack
    {
        public int Clicks;
        public int Suspected;
        public double? LastDownMs;
        public double? LastIntervalMs;
        public double? MinIntervalMs;
    }

    private readonly Dictionary<string, ButtonTrack> _tracks = new(StringComparer.OrdinalIgnoreCase);

    public double ThresholdMs { get; }

    public DoubleClickAnalyzer(double thresholdMs = DefaultDoubleClickThresholdMs)
    {
        ThresholdMs = Math.Clamp(thresholdMs, 20.0, 200.0);
    }

    public void Reset() => _tracks.Clear();

    public DoubleClickButtonStats RecordClick(string buttonName, double timestampMs)
    {
        if (!_tracks.TryGetValue(buttonName, out var track))
        {
            track = new ButtonTrack();
            _tracks[buttonName] = track;
        }

        track.Clicks++;
        if (track.LastDownMs is { } prev)
        {
            double delta = timestampMs - prev;
            if (delta >= 0)
            {
                track.LastIntervalMs = Math.Round(delta, 1);
                track.MinIntervalMs = track.MinIntervalMs is { } m ? Math.Min(m, track.LastIntervalMs.Value) : track.LastIntervalMs.Value;
                if (delta < ThresholdMs)
                    track.Suspected++;
            }
        }
        track.LastDownMs = timestampMs;

        return new DoubleClickButtonStats(
            buttonName,
            track.Clicks,
            track.Suspected,
            track.LastIntervalMs,
            track.MinIntervalMs);
    }

    public IReadOnlyList<DoubleClickButtonStats> Snapshot()
        => _tracks.Select(kv => new DoubleClickButtonStats(
            kv.Key,
            kv.Value.Clicks,
            kv.Value.Suspected,
            kv.Value.LastIntervalMs,
            kv.Value.MinIntervalMs)).ToList();
}

public sealed record CounterStrafeSample(
    string PairLabel,
    double SignedDeltaMs,
    bool IsOverlap,
    bool IsPerfect);

public sealed record CounterStrafeStats(
    int SampleCount,
    double AvgAbsDeltaMs,
    double PerfectRatePercent,
    CounterStrafeSample? Latest,
    IReadOnlyList<CounterStrafeSample> RecentSamples);

/// <summary>
/// FPS 磁轴急停与重叠时间分析器：
/// 记录反方向键（A↔D / W↔S）释放与按下之间的时间差：
/// - &lt; 0（IsOverlap = true）：两键存在同时按住的重叠（人物刹停变慢）；
/// - &gt;= 0（Gap）：前键抬起后切换到反方向键的空档（理想在 0～15ms 内）。
/// </summary>
public sealed class CounterStrafeAnalyzer
{
    public const double PerfectThresholdMs = 15.0;

    private readonly HashSet<string> _downKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, double> _lastUpMs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CounterStrafeSample> _samples = new();

    public void Reset()
    {
        _downKeys.Clear();
        _lastUpMs.Clear();
        _samples.Clear();
    }

    public CounterStrafeSample? RecordKeyDown(string keyId, double timestampMs)
    {
        string k = keyId.ToLowerInvariant();
        bool added = _downKeys.Add(k);
        if (!added) return null;

        string? opposite = k switch
        {
            "a" => "d",
            "d" => "a",
            "w" => "s",
            "s" => "w",
            _ => null,
        };
        if (opposite == null) return null;

        string pairLabel = k is "a" or "d" ? "A ↔ D" : "W ↔ S";
        if (_downKeys.Contains(opposite))
        {
            // 对向键尚未抬起即按下当前键（待对向键抬起再记录准确重叠毫秒，这里也可标为即时重叠 0ms 暂不入列）
            return null;
        }

        if (_lastUpMs.TryGetValue(opposite, out double prevUpMs))
        {
            double gapMs = timestampMs - prevUpMs;
            if (gapMs is >= 0 and <= 400.0)
            {
                var sample = new CounterStrafeSample(pairLabel, Math.Round(gapMs, 1), false, gapMs <= PerfectThresholdMs);
                PushSample(sample);
                return sample;
            }
        }
        return null;
    }

    public CounterStrafeSample? RecordKeyUp(string keyId, double timestampMs)
    {
        string k = keyId.ToLowerInvariant();
        _downKeys.Remove(k);
        _lastUpMs[k] = timestampMs;

        string? opposite = k switch
        {
            "a" => "d",
            "d" => "a",
            "w" => "s",
            "s" => "w",
            _ => null,
        };
        if (opposite == null) return null;

        // 如果对向键在当前键抬起之前就已经按下，说明存在 Overlap 重叠时间
        if (_downKeys.Contains(opposite) && _lastUpMs.TryGetValue($"__down:{opposite}", out double oppDownMs))
        {
            double overlapMs = timestampMs - oppDownMs;
            if (overlapMs is > 0 and <= 400.0)
            {
                string pairLabel = k is "a" or "d" ? "A ↔ D" : "W ↔ S";
                var sample = new CounterStrafeSample(pairLabel, Math.Round(-overlapMs, 1), true, overlapMs <= PerfectThresholdMs);
                PushSample(sample);
                return sample;
            }
        }
        return null;
    }

    public CounterStrafeSample? RecordKeyDownTracked(string keyId, double timestampMs)
    {
        string k = keyId.ToLowerInvariant();
        _lastUpMs[$"__down:{k}"] = timestampMs;
        return RecordKeyDown(k, timestampMs);
    }

    private void PushSample(CounterStrafeSample sample)
    {
        _samples.Add(sample);
        if (_samples.Count > 30)
            _samples.RemoveAt(0);
    }

    public CounterStrafeStats Snapshot()
    {
        if (_samples.Count == 0)
            return new CounterStrafeStats(0, 0, 0, null, []);

        double avgAbs = _samples.Average(s => Math.Abs(s.SignedDeltaMs));
        double perfectRate = _samples.Count(s => s.IsPerfect) * 100.0 / _samples.Count;
        return new CounterStrafeStats(
            _samples.Count,
            Math.Round(avgAbs, 1),
            Math.Round(perfectRate, 0),
            _samples[^1],
            _samples.ToArray());
    }
}
