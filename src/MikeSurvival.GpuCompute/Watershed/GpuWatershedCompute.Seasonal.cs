using System;
using System.Runtime.InteropServices;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuWatershedCompute
{
    public UnifiedCell2mClimateSummary[] BuildClimateSummary2mGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int totalDays = 365)
    {
        return RunOnGpuThread(() =>
            RunSeasonalSpinupOnWorker(
                EnsurePrimaryBasinOnWorker(),
                weather,
                startDayOfYear,
                totalDays,
                targetHourOfDay: 0.0,
                readbackClimateSummary: true,
                runStage2CanonicalSurfaceFlow: false) ?? Array.Empty<UnifiedCell2mClimateSummary>());
    }

    public void RunWinterSpinupGpu(
        RockiesWeatherModel weather,
        int startDayOfYear = 274,
        int targetDayOfYear = 121,
        double targetHourOfDay = 8.0,
        UnifiedSubBasinId? basinId = null,
        double targetWorldTimeSec = double.NaN)
    {
        int days = targetDayOfYear >= startDayOfYear
            ? targetDayOfYear - startDayOfYear
            : (365 - startDayOfYear) + targetDayOfYear;
        if (days <= 0 && targetHourOfDay <= 0.0)
            return;

        RunOnGpuThread(() =>
        {
            ResidentSubBasin target = basinId.HasValue
                ? (_residentBasins.TryGetValue(basinId.Value, out ResidentSubBasin? found)
                    ? found
                    : throw new InvalidOperationException($"Sub-basin {basinId.Value} is not resident in GpuWatershedCompute."))
                : EnsurePrimaryBasinOnWorker();
            RunSeasonalSpinupOnWorker(
                target,
                weather,
                startDayOfYear,
                days,
                targetHourOfDay,
                readbackClimateSummary: false,
                runStage2CanonicalSurfaceFlow: true,
                targetWorldTimeSec: targetWorldTimeSec);
        });
    }

    private UnifiedCell2mClimateSummary[]? RunSeasonalSpinupOnWorker(
        ResidentSubBasin b,
        RockiesWeatherModel weather,
        int startDayOfYear,
        int totalDays,
        double targetHourOfDay,
        bool readbackClimateSummary,
        bool runStage2CanonicalSurfaceFlow,
        double targetWorldTimeSec = double.NaN,
        Action? beginRouting = null)
    {
        if (weather == null)
            throw new ArgumentNullException(nameof(weather));
        ThrowIfDisposed();

        VulkanComputeDevice vk = _vk!;
        VulkanComputeDevice.GpuBuffer? savedClimateAccum = null;
        VulkanComputeDevice.GpuBuffer? expandedClimateAccum = null;
        bool completed = false;
        try
        {
            if (readbackClimateSummary)
            {
                ulong bytes = checked((ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuClimateAccumCell>());
                if (bytes > vk.MaxStorageBufferRangeBytes)
                    throw new InvalidOperationException($"Climate summary buffer requires {bytes} bytes. Device storage limit is {vk.MaxStorageBufferRangeBytes}.");
                var initAccum = new GpuClimateAccumCell[b.CellCount];
                for (int i = 0; i < b.CellCount; i++)
                    initAccum[i].MinSummerSat = 1.0f;
                if (b.BufClimateAccum!.VirtualSizeBytes < bytes)
                {
                    var next = vk.CreateStorageBuffer(bytes, preferHost: bytes > int.MaxValue / 2);
                    var old = b.BufClimateAccum;
                    savedClimateAccum = old;
                    expandedClimateAccum = next;
                    b.BufClimateAccum = next;
                    BindVerticalFields(b);
                    CountStorage(b);
                }
                for (int i = 0; i < b.CellCount; i += ChunkElements)
                {
                    int count = Math.Min(ChunkElements, b.CellCount - i);
                    vk.BufferUpdate(
                        b.BufClimateAccum!,
                        (ulong)i * (ulong)Marshal.SizeOf<GpuClimateAccumCell>(),
                        MemoryMarshal.AsBytes(initAccum.AsSpan(i, count)));
                }
            }

            double growingSeconds = 0.0;
            double totalClimateSeconds = 0.0;
            int totalClimateTicks = 0;

            double totalSec = totalDays * 86400.0 + Math.Clamp(targetHourOfDay, 0.0, 23.99) * 3600.0;
            double curSimSec = double.IsNaN(targetWorldTimeSec)
                ? weather.SimTimeSeconds.Seconds().ToDisplayDouble()
                : targetWorldTimeSec;
            bool isClimateSummaryMode = readbackClimateSummary;
            double spinupStartWtSec = isClimateSummaryMode ? curSimSec : (curSimSec - totalSec);
            double minuteSec = UnifiedWatershedConstants.CanonicalVerticalDtSeconds.Seconds().ToDisplayDouble();
            double routeEndSec = Math.Floor(curSimSec / minuteSec) * minuteSec;
            int minuteCount = runStage2CanonicalSurfaceFlow
                ? (int)Math.Floor(Math.Clamp(routeEndSec - spinupStartWtSec, 0.0, 6 * 3600.0) / minuteSec)
                : 0;
            double routeStartSec = routeEndSec - minuteCount * minuteSec;
            double stage1EndSec = runStage2CanonicalSurfaceFlow ? Math.Max(0.0, routeStartSec - spinupStartWtSec) : totalSec;

            // Stage 1 spin-up uses RockiesWeatherOverride.Auto so pre-Day-1 seasonal snowpack and
            // regolith moisture reflect natural water-year weather even when live Day-1 play overrides
            // weather; climate summary mode preserves the caller's weather model settings without mutating it.
            RockiesWeatherOverride? stage1Override = isClimateSummaryMode ? null : RockiesWeatherOverride.Auto;

            double cursorSec = 0.0;
            while (cursorSec + 1.0 < stage1EndSec)
            {
                int dayIdx = (int)Math.Floor(cursorSec / 86400.0);
                int doy = ((startDayOfYear - 1 + dayIdx) % 365) + 1;
                bool isDormantWinter = doy >= 320 || doy <= 60;
                bool isGrowing = doy >= 120 && doy <= 275;
                bool isSummer = doy >= 165 && doy <= 250;

                double stepSec = isDormantWinter ? 43200.0 : 21600.0;
                if (cursorSec + stepSec > stage1EndSec)
                    stepSec = stage1EndSec - cursorSec;

                double sampleMidSec = cursorSec + 0.5 * stepSec;
                WorldTimeSeconds wt = WorldTimeSeconds.Seconds(spinupStartWtSec + sampleMidSec);
                uint climateFlags = ClimateFlagDrained
                    | (readbackClimateSummary
                        ? (ClimateFlagAccum
                           | (isGrowing ? ClimateFlagGrowing : 0u)
                           | (isSummer ? ClimateFlagSummer : 0u))
                        : 0u);

                vk.BufferUpdate(
                    b.BufVertParams!,
                    0UL,
                    BuildWeatherGrid(b, weather, wt, stage1Override, (float)stepSec, climateFlags));

                RecordVerticalPass(b, (float)stepSec, seasonal: true);

                // One interval can stream a multi-gigabyte dynamic field across
                // the host bus. Finish it before queuing another whole survey.
                vk.SubmitAndSync();

                totalClimateSeconds += stepSec;
                if (isGrowing)
                    growingSeconds += stepSec;
                totalClimateTicks++;
                cursorSec += stepSec;
            }

            beginRouting?.Invoke();
            if (minuteCount > 0)
            {
                AdvanceSingleBasinMinutesOnWorker(
                    b,
                    minuteCount,
                    weather,
                    WorldTimeSeconds.Seconds(routeStartSec),
                    UnifiedWatershedConstants.CanonicalSurfaceFlowSubstepsPerMinute);
            }
            else
            {
                ulong bytes = (ulong)b.CellCount * (ulong)Marshal.SizeOf<GpuDynCell>();
                vk.BufferCopy(b.BufDyn[b.CurrBuf]!, b.BufDyn[b.PrevBuf]!, 0UL, 0UL, bytes);
                vk.SubmitAndSync();
                if (!isClimateSummaryMode)
                    b.LastCanonicalMinute = (long)Math.Floor(routeEndSec / minuteSec);
            }

            if (!readbackClimateSummary)
            {
                completed = true;
                return null;
            }

            GpuClimateAccumCell[] raw = FromBytes<GpuClimateAccumCell>(vk.BufferGetData(b.BufClimateAccum!));
            var summary = new UnifiedCell2mClimateSummary[b.CellCount];
            double invGrowSec = growingSeconds > 0.0 ? 1.0 / growingSeconds : 0.0;
            double invTotSec = totalClimateSeconds > 0.0 ? 1.0 / totalClimateSeconds : 0.0;
            double invTotTicks = totalClimateTicks > 0 ? 1.0 / totalClimateTicks : 0.0;
            for (int i = 0; i < b.CellCount; i++)
            {
                summary[i] = new UnifiedCell2mClimateSummary(
                    Fraction.Of(raw[i].SumGrowSat * invGrowSec),
                    Fraction.Of(raw[i].MinSummerSat),
                    Fraction.Of(raw[i].SumSnowFree * invTotSec),
                    // Preserve unweighted interval-count semantics per design/hydrology-design.md.
                    Fraction.Of(raw[i].SumStanding * invTotTicks));
            }
            if (ReferenceEquals(b, _primaryBasin))
                PublishPrimary(b, summary);
            completed = true;
            return summary;
        }
        finally
        {
            if (expandedClimateAccum != null)
            {
                b.BufClimateAccum = savedClimateAccum;
                try
                {
                    if (_vk != null && !_vk.HasCommandFailure && !_vk.IsDisposed)
                    {
                        try
                        {
                            BindVerticalFields(b);
                        }
                        catch when (!completed || _vk.HasCommandFailure || _vk.IsDisposed)
                        {
                            // Preserve any primary exception and avoid re-throwing on a failed/disposed device.
                        }
                    }
                }
                finally
                {
                    _vk?.FreeBuffer(expandedClimateAccum);
                    CountStorage(b);
                }
            }
        }
    }
}
