using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MikeSurvival.GpuCompute;

/// <summary>One time ledger shared by geological terrain and live water. Scheduling only.</summary>
public sealed partial class WatershedGpuBudget
{
    private const double MsPerPercentOfSecond = 10.0; // 1% of 1000 ms = 10 ms
    private const double MinFramePressure = 0.25;
    private const double MaxFramePressure = 4.0;
    private const double BurstWindowSeconds = 0.002; // 2 ms burst allowance smooths admissions inside the rolling second.

    // Public JSON snapshot contract serialized by Main.LiveBridge.cs — keep property names stable.
    public readonly record struct Timing(
        int TargetPercent,
        double ActiveMs,
        double BackgroundMs,
        double OverrunMs,
        int WindowPackets,
        int FenceEstimates,
        double LargestBackgroundPacketMs,
        long SubmittedPackets,
        long ForegroundOverruns,
        double FramePressure,
        double TotalActiveMs,
        double TotalBackgroundMs,
        long TotalFenceEstimates)
    {
        public double SpareForBackgroundPercent =>
            Math.Max(0.0, TargetPercent / Math.Max(1.0, FramePressure) - ActiveMs / MsPerPercentOfSecond);
    }

    private readonly object _timeLock = new();
    private readonly Queue<(long EndTicks, long ElapsedTicks, bool Background, bool Estimated)> _window = new();
    private long _activeTicks;
    private long _backgroundTicks;
    private long _submittedPackets;
    private long _foregroundOverruns;
    private long _lastRefillTicks = Stopwatch.GetTimestamp();
    private int _windowEstimatedCount;
    private long _totalActiveTicks;
    private long _totalBackgroundTicks;
    private long _totalEstimatedCount;
    private double _creditTicks;
    private double _framePressure = 1.0;
    private int _foregroundRequests;

    internal void BeginForegroundRequest()
    {
        lock (_timeLock)
            ++_foregroundRequests;
    }

    internal void EndForegroundRequest()
    {
        lock (_timeLock)
        {
            if (_foregroundRequests > 0)
                --_foregroundRequests;
        }
    }

    private int _targetPercent = 10;
    public int TimePercent
    {
        get => _targetPercent;
        init => _targetPercent = value is >= 1 and <= 100
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public void ReportFrame(double elapsedMs, double targetMs)
    {
        if (!double.IsFinite(elapsedMs) || !double.IsFinite(targetMs) || elapsedMs <= 0.0 || targetMs <= 0.0)
            return;
        lock (_timeLock)
            _framePressure += (Math.Clamp(elapsedMs / targetMs, MinFramePressure, MaxFramePressure) - _framePressure) / 16.0;
    }

    private void Advance(long nowTicks)
    {
        while (_window.TryPeek(out var sample) && nowTicks - sample.EndTicks >= Stopwatch.Frequency)
        {
            _window.Dequeue();
            if (sample.Background) _backgroundTicks -= sample.ElapsedTicks;
            else _activeTicks -= sample.ElapsedTicks;
            if (sample.Estimated) --_windowEstimatedCount;
        }
        double deltaTicks = Math.Max(0L, nowTicks - _lastRefillTicks);
        double refillTicks = deltaTicks * (TimePercent / 100.0) / Math.Max(1.0, _framePressure);
        _creditTicks = Math.Min(Stopwatch.Frequency * BurstWindowSeconds, _creditTicks + refillTicks);
        _lastRefillTicks = nowTicks;
    }

    internal void ChargeTime(long elapsedTicks, bool background, bool estimated)
    {
        lock (_timeLock)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            Advance(nowTicks);
            _window.Enqueue((nowTicks, elapsedTicks, background, estimated));
            if (background)
            {
                _backgroundTicks += elapsedTicks;
                _totalBackgroundTicks += elapsedTicks;
            }
            else
            {
                _activeTicks += elapsedTicks;
                _totalActiveTicks += elapsedTicks;
            }
            if (estimated)
            {
                ++_windowEstimatedCount;
                ++_totalEstimatedCount;
            }
            ++_submittedPackets;
            long allowanceTicks = Stopwatch.Frequency * TimePercent / 100;
            if (!background && _activeTicks + _backgroundTicks > allowanceTicks)
                ++_foregroundOverruns;
            _creditTicks = Math.Max(-allowanceTicks, _creditTicks - elapsedTicks);
        }
    }

    internal bool AdmitBackground()
    {
        lock (_timeLock)
        {
            Advance(Stopwatch.GetTimestamp());
            double effectiveAllowanceTicks = (Stopwatch.Frequency * (TimePercent / 100.0)) / Math.Max(1.0, _framePressure);
            return _foregroundRequests == 0
                && _creditTicks > 0.0
                && (_activeTicks + _backgroundTicks) < effectiveAllowanceTicks;
        }
    }

    public Timing Time
    {
        get
        {
            lock (_timeLock)
            {
                Advance(Stopwatch.GetTimestamp());
                long peakBackgroundTicks = 0;
                foreach (var sample in _window)
                {
                    if (sample.Background)
                        peakBackgroundTicks = Math.Max(peakBackgroundTicks, sample.ElapsedTicks);
                }
                double ticksToMs = 1000.0 / Stopwatch.Frequency;
                return new Timing(
                    TimePercent,
                    _activeTicks * ticksToMs,
                    _backgroundTicks * ticksToMs,
                    Math.Max(0.0, (_activeTicks + _backgroundTicks) * ticksToMs - TimePercent * MsPerPercentOfSecond),
                    _window.Count,
                    _windowEstimatedCount,
                    peakBackgroundTicks * ticksToMs,
                    _submittedPackets,
                    _foregroundOverruns,
                    _framePressure,
                    _totalActiveTicks * ticksToMs,
                    _totalBackgroundTicks * ticksToMs,
                    _totalEstimatedCount);
            }
        }
    }
}
