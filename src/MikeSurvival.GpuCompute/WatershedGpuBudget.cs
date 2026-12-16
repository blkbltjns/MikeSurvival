using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace MikeSurvival.GpuCompute;

/// <summary>One time ledger shared by geological terrain and live water. Scheduling only.</summary>
public sealed partial class WatershedGpuBudget
{
    public readonly record struct Timing(int TargetPercent,double ActiveMs,double BackgroundMs,
        double OverrunMs,int WindowPackets,int FenceEstimates,double LargestBackgroundPacketMs,
        long SubmittedPackets,long ForegroundOverruns,double FramePressure,
        double TotalActiveMs,double TotalBackgroundMs,long TotalFenceEstimates)
    {
        public double SpareForBackgroundPercent =>
            Math.Max(0,TargetPercent/Math.Max(1,FramePressure)-ActiveMs/10);
    }

    private readonly object _timeLock=new();
    private readonly Queue<(long End,long Ticks,bool Background,bool Estimated)> _window=new();
    private long _active,_background,_packets,_overruns,_lastRefill;
    private int _estimated;
    private long _totalActive,_totalBackground,_totalEstimated;
    private double _credit,_pressure=1;
    private int _liveRequests;
    internal void BeginLiveRequest() { lock (_timeLock) ++_liveRequests; }
    internal void EndLiveRequest() { lock (_timeLock) --_liveRequests; }

    private int _target=10;
    public int TimePercent
    {
        get => _target;
        init => _target=value is >=1 and <=100 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public void ReportFrame(double elapsedMs,double targetMs)
    {
        if (!(elapsedMs>0 && targetMs>0)) return;
        lock (_timeLock)
            _pressure += (Math.Clamp(elapsedMs/targetMs,0.25,4)-_pressure)/16;
    }

    private void Advance(long now)
    {
        while (_window.TryPeek(out var sample) && now-sample.End>=Stopwatch.Frequency)
        {
            _window.Dequeue();
            if (sample.Background) _background-=sample.Ticks; else _active-=sample.Ticks;
            if (sample.Estimated) --_estimated;
        }
        // A 2 ms burst allowance smooths admissions inside the rolling second.
        double refill=(now-_lastRefill)*(TimePercent/100d)/Math.Max(1,_pressure);
        _credit=Math.Min(Stopwatch.Frequency/500d,_credit+refill);
        _lastRefill=now;
    }

    internal void ChargeTime(long elapsed,bool background,bool estimated)
    {
        lock (_timeLock)
        {
            long now=Stopwatch.GetTimestamp();
            Advance(now);
            _window.Enqueue((now,elapsed,background,estimated));
            if (background) _background+=elapsed; else _active+=elapsed;
            if (background) _totalBackground+=elapsed; else _totalActive+=elapsed;
            if (estimated) { ++_estimated; ++_totalEstimated; }
            ++_packets;
            long allowance=Stopwatch.Frequency*TimePercent/100;
            if (!background && _active+_background>allowance) ++_overruns;
            _credit=Math.Max(-allowance,_credit-elapsed);
        }
    }

    internal bool AdmitBackground()
    {
        lock (_timeLock)
        {
            Advance(Stopwatch.GetTimestamp());
            return _liveRequests==0 && _credit>0 && _active+_background<Stopwatch.Frequency*TimePercent/100;
        }
    }

    public Timing Time
    {
        get
        {
            lock (_timeLock)
            {
                Advance(Stopwatch.GetTimestamp());
                long peak=0;
                foreach (var sample in _window) if(sample.Background) peak=Math.Max(peak,sample.Ticks);
                double ms=1000d/Stopwatch.Frequency;
                return new Timing(TimePercent,_active*ms,_background*ms,
                    Math.Max(0,(_active+_background)*ms-TimePercent*10d),_window.Count,_estimated,
                    peak*ms,_packets,_overruns,_pressure,_totalActive*ms,_totalBackground*ms,_totalEstimated);
            }
        }
    }
}
