using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model;

/// <summary>
/// Step-mean boundary flux record stored in a canonical epoch slot of <see cref="OutflowHydrographRing"/>.
/// Carries surface discharge Q_out, lateral Darcy subsurface flux Q_sub,out, and volumetric solid
/// sediment flux Q_s,out so asynchronous upstream/downstream catch-up conserves all three identically.
/// </summary>
public readonly struct RingFluxSlot : IEquatable<RingFluxSlot>
{
    public static RingFluxSlot Zero { get; } = new(
        DischargeM3PerSec.Zero,
        DischargeM3PerSec.Zero,
        SedimentFluxM3PerSec.Zero);

    public DischargeM3PerSec SurfaceQ { get; }
    public DischargeM3PerSec SubsurfaceDarcyQ { get; }
    public SedimentFluxM3PerSec SedimentQs { get; }

    public RingFluxSlot(
        DischargeM3PerSec surfaceQ,
        DischargeM3PerSec subsurfaceDarcyQ,
        SedimentFluxM3PerSec sedimentQs)
    {
        SurfaceQ = surfaceQ;
        SubsurfaceDarcyQ = subsurfaceDarcyQ;
        SedimentQs = sedimentQs;
    }

    public bool Equals(RingFluxSlot other)
        => SurfaceQ == other.SurfaceQ
        && SubsurfaceDarcyQ == other.SubsurfaceDarcyQ
        && SedimentQs == other.SedimentQs;

    public override bool Equals(object? obj) => obj is RingFluxSlot other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(SurfaceQ, SubsurfaceDarcyQ, SedimentQs);
    public static bool operator ==(RingFluxSlot a, RingFluxSlot b) => a.Equals(b);
    public static bool operator !=(RingFluxSlot a, RingFluxSlot b) => !a.Equals(b);
}

/// <summary>
/// Lazy-allocated, pooled, dual-tier canonical epoch-indexed Outflow Hydrograph Ring Buffer.
/// Allocated strictly on fixed exit/confluence sub-cells whose downstream receiver lags behind
/// (0 B overhead on lockstep interiors) and released back to <see cref="OutflowHydrographRingPool"/>
/// automatically once downstream catches up to lockstep.
/// </summary>
public sealed class OutflowHydrographRing
{
    private readonly RingFluxSlot[] _subDailySlots;
    private readonly RingFluxSlot[] _dailySlots;

    // Exact volume-conserving sub-daily -> daily rollup (bitmask prevents double counting).
    private long _rollupDay;
    private uint _rollupSlotMask;
    private DischargeM3PerSec _rollupSumSurfaceQ;
    private DischargeM3PerSec _rollupSumSubsurfaceQ;
    private SedimentFluxM3PerSec _rollupSumSedimentQs;

    public int SubDailyCapacity { get; }
    public int DailyCapacity { get; }

    public long OldestSubDailyEpoch { get; private set; }
    public long LatestSubDailyEpoch { get; private set; }
    public long OldestDailyEpoch { get; private set; }
    public long LatestDailyEpoch { get; private set; }

    // Regime 3 live sub-hour exit accumulator (zero 1-hour lag for flash floods crossing borders).
    public WorldTimeSeconds LastExitTime { get; private set; }
    public DischargeM3PerSec LiveExitQ { get; private set; }
    public DischargeM3PerSec LiveExitSubsurfaceQ { get; private set; }
    public SedimentFluxM3PerSec LiveExitQs { get; private set; }
    public VolumeM3 PartialSubDailySurfaceVol { get; private set; }
    public VolumeM3 PartialSubDailySubsurfaceVol { get; private set; }
    public VolumeM3 PartialSubDailySedimentVol { get; private set; }

    public OutflowHydrographRing(
        int subDailyCapacity = WatershedHistoryConstants.DefaultHourlyRingCapacity,
        int dailyCapacity = WatershedHistoryConstants.DefaultDailyRingCapacity)
    {
        if (subDailyCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(subDailyCapacity), "SubDailyCapacity must be positive.");
        if (dailyCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(dailyCapacity), "DailyCapacity must be positive.");

        SubDailyCapacity = subDailyCapacity;
        DailyCapacity = dailyCapacity;
        _subDailySlots = new RingFluxSlot[subDailyCapacity];
        _dailySlots = new RingFluxSlot[dailyCapacity];
        Reset();
    }

    public void Reset()
    {
        Array.Clear(_subDailySlots, 0, _subDailySlots.Length);
        Array.Clear(_dailySlots, 0, _dailySlots.Length);

        _rollupDay = long.MinValue;
        _rollupSlotMask = 0u;
        _rollupSumSurfaceQ = DischargeM3PerSec.Zero;
        _rollupSumSubsurfaceQ = DischargeM3PerSec.Zero;
        _rollupSumSedimentQs = SedimentFluxM3PerSec.Zero;

        OldestSubDailyEpoch = long.MaxValue;
        LatestSubDailyEpoch = long.MinValue;
        OldestDailyEpoch = long.MaxValue;
        LatestDailyEpoch = long.MinValue;

        LastExitTime = WorldTimeSeconds.Zero;
        LiveExitQ = DischargeM3PerSec.Zero;
        LiveExitSubsurfaceQ = DischargeM3PerSec.Zero;
        LiveExitQs = SedimentFluxM3PerSec.Zero;
        PartialSubDailySurfaceVol = VolumeM3.Zero;
        PartialSubDailySubsurfaceVol = VolumeM3.Zero;
        PartialSubDailySedimentVol = VolumeM3.Zero;
    }

    public void WriteDay(long slotDay, in RingFluxSlot slot)
    {
        int idx = PosMod(slotDay, DailyCapacity);
        _dailySlots[idx] = slot;

        if (LatestDailyEpoch == long.MinValue)
        {
            OldestDailyEpoch = slotDay;
            LatestDailyEpoch = slotDay;
        }
        else
        {
            if (slotDay > LatestDailyEpoch)
                LatestDailyEpoch = slotDay;
            if (slotDay < OldestDailyEpoch)
                OldestDailyEpoch = slotDay;

            long minRetained = LatestDailyEpoch - DailyCapacity + 1;
            if (OldestDailyEpoch < minRetained)
                OldestDailyEpoch = minRetained;
        }
    }

    /// <summary>
    /// Writes a canonical sub-daily slot (default 24 hourly slots/day) and simultaneously rolls up
    /// the exact volume-conserving daily mean into the daily tier once all slots in the day arrive.
    /// </summary>
    public void WriteSubDaily(long slotIndex, int slotsPerDay, in RingFluxSlot slot)
    {
        if (slotsPerDay <= 0 || slotsPerDay > 24)
            throw new ArgumentOutOfRangeException(nameof(slotsPerDay), "slotsPerDay must be in [1, 24].");

        int idx = PosMod(slotIndex, SubDailyCapacity);
        _subDailySlots[idx] = slot;

        if (LatestSubDailyEpoch == long.MinValue)
        {
            OldestSubDailyEpoch = slotIndex;
            LatestSubDailyEpoch = slotIndex;
        }
        else
        {
            if (slotIndex > LatestSubDailyEpoch)
                LatestSubDailyEpoch = slotIndex;
            if (slotIndex < OldestSubDailyEpoch)
                OldestSubDailyEpoch = slotIndex;

            long minRetained = LatestSubDailyEpoch - SubDailyCapacity + 1;
            if (OldestSubDailyEpoch < minRetained)
                OldestSubDailyEpoch = minRetained;
        }

        // Exact volume-conserving sub-daily -> daily rollup: Q_day = (1/N) * sum(Q_slot).
        long day = WatershedHistoryConstants.FloorDiv(slotIndex, slotsPerDay);
        int slotInDay = (int)(slotIndex - day * slotsPerDay);
        if (day != _rollupDay)
        {
            _rollupDay = day;
            _rollupSlotMask = 0u;
            _rollupSumSurfaceQ = DischargeM3PerSec.Zero;
            _rollupSumSubsurfaceQ = DischargeM3PerSec.Zero;
            _rollupSumSedimentQs = SedimentFluxM3PerSec.Zero;
        }

        uint bit = 1u << slotInDay;
        if ((_rollupSlotMask & bit) == 0u)
        {
            _rollupSlotMask |= bit;
            _rollupSumSurfaceQ += slot.SurfaceQ;
            _rollupSumSubsurfaceQ += slot.SubsurfaceDarcyQ;
            _rollupSumSedimentQs += slot.SedimentQs;

            uint fullMask = slotsPerDay == 32 ? uint.MaxValue : ((1u << slotsPerDay) - 1u);
            if (_rollupSlotMask == fullMask)
            {
                Fraction countFrac = Fraction.Of(slotsPerDay);
                var dailyMean = new RingFluxSlot(
                    _rollupSumSurfaceQ / countFrac,
                    _rollupSumSubsurfaceQ / countFrac,
                    _rollupSumSedimentQs / countFrac);
                WriteDay(day, in dailyMean);
            }
        }
    }

    /// <summary>Regime 3 live sub-hour exit accumulation for active flash-flood coupling.</summary>
    public void AccumulateSubHour(
        WorldTimeSeconds worldTime,
        WorldSeconds dt,
        in RingFluxSlot liveFlux)
    {
        LastExitTime = worldTime;
        LiveExitQ = liveFlux.SurfaceQ;
        LiveExitSubsurfaceQ = liveFlux.SubsurfaceDarcyQ;
        LiveExitQs = liveFlux.SedimentQs;
        PartialSubDailySurfaceVol += liveFlux.SurfaceQ * dt;
        PartialSubDailySubsurfaceVol += liveFlux.SubsurfaceDarcyQ * dt;
        PartialSubDailySedimentVol += liveFlux.SedimentQs * dt;
    }

    /// <summary>
    /// Flushes accumulated Regime 3 sub-hour exit volumes into a canonical sub-daily slot at slot rollover
    /// and resets the partial-slot accumulators.
    /// </summary>
    public void FlushSubHourToSlot(long slotIndex, int slotsPerDay, WorldSeconds slotDuration)
    {
        var meanSlot = new RingFluxSlot(
            PartialSubDailySurfaceVol / slotDuration,
            PartialSubDailySubsurfaceVol / slotDuration,
            SedimentFluxM3PerSec.FromVolumeRate(PartialSubDailySedimentVol, slotDuration));
        WriteSubDaily(slotIndex, slotsPerDay, in meanSlot);

        PartialSubDailySurfaceVol = VolumeM3.Zero;
        PartialSubDailySubsurfaceVol = VolumeM3.Zero;
        PartialSubDailySedimentVol = VolumeM3.Zero;
    }

    public bool TryReadDay(long slotDay, out RingFluxSlot slot)
    {
        if (LatestDailyEpoch != long.MinValue && slotDay >= OldestDailyEpoch && slotDay <= LatestDailyEpoch)
        {
            slot = _dailySlots[PosMod(slotDay, DailyCapacity)];
            return true;
        }

        slot = RingFluxSlot.Zero;
        return false;
    }

    public bool TryReadSubDaily(long slotIndex, out RingFluxSlot slot)
    {
        if (LatestSubDailyEpoch != long.MinValue && slotIndex >= OldestSubDailyEpoch && slotIndex <= LatestSubDailyEpoch)
        {
            slot = _subDailySlots[PosMod(slotIndex, SubDailyCapacity)];
            return true;
        }

        slot = RingFluxSlot.Zero;
        return false;
    }

    public bool HasDailyCoverage(long startDayInclusive, long endDayExclusive)
    {
        if (startDayInclusive >= endDayExclusive)
            return true;
        return LatestDailyEpoch != long.MinValue
            && startDayInclusive >= OldestDailyEpoch
            && (endDayExclusive - 1) <= LatestDailyEpoch;
    }

    public bool HasSubDailyCoverage(long startSlotInclusive, long endSlotExclusive)
    {
        if (startSlotInclusive >= endSlotExclusive)
            return true;
        return LatestSubDailyEpoch != long.MinValue
            && startSlotInclusive >= OldestSubDailyEpoch
            && (endSlotExclusive - 1) <= LatestSubDailyEpoch;
    }

    /// <summary>Approximate managed heap footprint in bytes for this allocated exit ring.</summary>
    public int EstimateMemoryBytes()
    {
        // Object header (16B) + scalar fields (~160B) + 2 array headers (48B)
        // + (SubDailyCapacity + DailyCapacity) * 24 B (3 typed unit structs per slot)
        const int fixedOverheadBytes = 224;
        const int bytesPerSlot = 24;
        return fixedOverheadBytes + (SubDailyCapacity + DailyCapacity) * bytesPerSlot;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int PosMod(long x, int m)
    {
        int r = (int)(x % m);
        return r < 0 ? r + m : r;
    }
}

/// <summary>
/// Thread-safe lazy allocation pool for <see cref="OutflowHydrographRing"/> instances on asynchronous
/// watershed frontiers. Keeps active allocated count at zero whenever all partitions run in lockstep.
/// </summary>
public sealed class OutflowHydrographRingPool
{
    private readonly object _sync = new();
    private readonly Stack<OutflowHydrographRing> _pool = new();
    private readonly int _subDailyCapacity;
    private readonly int _dailyCapacity;
    private readonly int _maxPooledCount;
    private int _activeCount;

    public int SubDailyCapacity => _subDailyCapacity;
    public int DailyCapacity => _dailyCapacity;

    public int ActiveAllocatedCount
    {
        get { lock (_sync) return _activeCount; }
    }

    public int PooledCount
    {
        get { lock (_sync) return _pool.Count; }
    }

    public int ActiveMemoryBytes
    {
        get
        {
            lock (_sync)
            {
                if (_activeCount == 0)
                    return 0;
                const int fixedOverheadBytes = 224;
                const int bytesPerSlot = 24;
                int bytesPerRing = fixedOverheadBytes + (_subDailyCapacity + _dailyCapacity) * bytesPerSlot;
                return _activeCount * bytesPerRing;
            }
        }
    }

    public OutflowHydrographRingPool(
        int subDailyCapacity = WatershedHistoryConstants.DefaultHourlyRingCapacity,
        int dailyCapacity = WatershedHistoryConstants.DefaultDailyRingCapacity,
        int maxPooledCount = 256)
    {
        if (subDailyCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(subDailyCapacity));
        if (dailyCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(dailyCapacity));
        if (maxPooledCount < 0)
            throw new ArgumentOutOfRangeException(nameof(maxPooledCount));

        _subDailyCapacity = subDailyCapacity;
        _dailyCapacity = dailyCapacity;
        _maxPooledCount = maxPooledCount;
    }

    public OutflowHydrographRing Rent()
    {
        lock (_sync)
        {
            _activeCount++;
            if (_pool.Count > 0)
            {
                OutflowHydrographRing reused = _pool.Pop();
                reused.Reset();
                return reused;
            }
        }

        return new OutflowHydrographRing(_subDailyCapacity, _dailyCapacity);
    }

    public void Return(OutflowHydrographRing? ring)
    {
        if (ring is null)
            return;

        ring.Reset();
        lock (_sync)
        {
            if (_activeCount > 0)
                _activeCount--;
            if (_pool.Count < _maxPooledCount
                && ring.SubDailyCapacity == _subDailyCapacity
                && ring.DailyCapacity == _dailyCapacity)
            {
                _pool.Push(ring);
            }
        }
    }
}
