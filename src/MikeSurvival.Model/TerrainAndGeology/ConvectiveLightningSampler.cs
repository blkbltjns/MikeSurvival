using System;
using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>
/// Deterministic storm-horizon cloud-to-ground lightning sampler (540–2,200 m outer annulus)
/// driven directly by <see cref="RockiesWeatherModel.FillActiveConvectiveCells"/> and
/// <see cref="RockiesWeatherModel.EvaluateConvectiveFlashDensity"/> without materializing distant eco cells.
/// </summary>
internal static class ConvectiveLightningSampler
{
    private const int MaxActiveConvectiveCells = 32;
    private const int HorizonSectorSearchRadius = 9;
    private const int ElevationProbesPerSector = 3;
    private const long MaxAdditionalSlotsPerPoll = 8L;

    private static readonly WorldSeconds SlotDurationSeconds = WorldSeconds.Seconds(2.0);
    private static readonly WorldSeconds SecondsPerHour = WorldSeconds.Seconds(3600.0);
    private static readonly Meter SectorSpanMeters = Meter.Create(256.0);
    private static readonly AreaM2 SquareMetersPerKm2 = AreaM2.SquareMeters(1_000_000.0);
    private static readonly Meter MinStrikeRadiusMeters = Meter.Create(540.0);
    private static readonly Meter MaxStrikeRadiusMeters = Meter.Create(2200.0);
    private static readonly Fraction HalfFrac = Fraction.Of(0.5);
    private static readonly Fraction ProbeMarginFrac = Fraction.Of(0.08);
    private static readonly Fraction ProbeSpanFrac = Fraction.Of(0.84);
    private static readonly Fraction InvTwentyBitScale = Fraction.One / Fraction.Of(0x100000L);
    private static readonly CurrentKiloAmps FlashBrightnessScaleKiloAmps = CurrentKiloAmps.KiloAmps(120.0);
    private static readonly Fraction MinFlashIntensityFrac = Fraction.Of(0.55);
    private static readonly Fraction FlashIntensityRangeFrac = Fraction.Of(0.45);

    public static int PollDistantHorizonStrikes(
        TerrainField terrain,
        Meter centerXMeters,
        Meter centerZMeters,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        List<EcoLightningStrikeEvent> eventsOut,
        int maxEvents)
    {
        if (terrain is null) throw new ArgumentNullException(nameof(terrain));
        if (eventsOut is null) throw new ArgumentNullException(nameof(eventsOut));
        if (windowEnd <= windowStart || maxEvents <= 0)
            return 0;

        RockiesWeatherModel weather = terrain.Weather;
        RockiesWeatherOverride activeOverride = weather.Override;
        if (activeOverride != RockiesWeatherOverride.Auto && activeOverride != RockiesWeatherOverride.SummerMonsoonStorm)
            return 0;

        WorldTimeSeconds midTime = windowStart + (windowEnd - windowStart) * HalfFrac;
        Span<ConvectiveCloudCellInfo> activeCells = stackalloc ConvectiveCloudCellInfo[MaxActiveConvectiveCells];
        int activeCellCount = weather.FillActiveConvectiveCells(centerXMeters, centerZMeters, midTime, activeCells);
        if (activeCellCount == 0)
            return 0;

        ReadOnlySpan<ConvectiveCloudCellInfo> cells = activeCells.Slice(0, activeCellCount);
        Fraction slotSeconds = SlotDurationSeconds.Seconds();
        long firstSlot = (windowStart.Seconds() / slotSeconds).FloorToLong() + 1L;
        long lastSlot = (windowEnd.Seconds() / slotSeconds).FloorToLong();
        if (lastSlot < firstSlot)
            return 0;
        if (lastSlot - firstSlot > MaxAdditionalSlotsPerPoll)
            firstSlot = lastSlot - MaxAdditionalSlotsPerPoll;

        Fraction sectorAreaKm2 = (SectorSpanMeters * SectorSpanMeters) / SquareMetersPerKm2;
        Fraction slotHourScale = sectorAreaKm2 * (SlotDurationSeconds / SecondsPerHour);

        int centerSectorX = (centerXMeters / SectorSpanMeters).FloorToInt();
        int centerSectorZ = (centerZMeters / SectorSpanMeters).FloorToInt();
        ulong worldSeed = terrain.WorldSeed;
        List<EcoLightningStrikeEvent>? candidates = null;

        // Scan all sectors in the horizon annulus without early-exit truncation so directional
        // strike distribution across NW/NE/SW/SE is unbiased when capped at maxEvents.
        for (long slot = firstSlot; slot <= lastSlot; slot++)
        {
            WorldTimeSeconds slotTime = WorldTimeSeconds.Seconds(Fraction.Of(slot) * slotSeconds);
            for (int dz = -HorizonSectorSearchRadius; dz <= HorizonSectorSearchRadius; dz++)
            {
                int sectorZ = centerSectorZ + dz;
                Meter sectorCenterZ = SectorSpanMeters * (Fraction.Of(sectorZ) + HalfFrac);
                for (int dx = -HorizonSectorSearchRadius; dx <= HorizonSectorSearchRadius; dx++)
                {
                    int sectorX = centerSectorX + dx;
                    Meter sectorCenterX = SectorSpanMeters * (Fraction.Of(sectorX) + HalfFrac);
                    Meter centerDistance = Meter.Hypot(sectorCenterX - centerXMeters, sectorCenterZ - centerZMeters);
                    if (centerDistance < MinStrikeRadiusMeters || centerDistance > MaxStrikeRadiusMeters)
                        continue;

                    RockiesWeatherModel.EvaluateConvectiveFlashDensity(
                        cells, sectorCenterX, sectorCenterZ,
                        out FlashDensityPerKm2PerHour flashDensity, out Fraction positiveCgFrac);
                    if (flashDensity <= FlashDensityPerKm2PerHour.Zero)
                        continue;

                    Fraction strikeProbability = flashDensity.PerKm2PerHour() * slotHourScale;
                    ulong strikeHash = EcoDeterministicHash.Mix64(
                        (worldSeed ^ ((ulong)(uint)sectorX * 0x9E3779B97F4A7C15UL)
                        ^ ((ulong)(uint)sectorZ * 0xBF58476D1CE4E5B9UL)
                        ^ ((ulong)slot * 0x94D049BB133111EBUL) ^ 0x484F52495A4F4E53UL) + 0x9E3779B97F4A7C15UL);
                    if (EcoDeterministicHash.ToUnitFraction(strikeHash) >= strikeProbability)
                        continue;

                    Meter bestX = sectorCenterX;
                    Meter bestZ = sectorCenterZ;
                    Meter bestElevationAsl = Meter.Zero;
                    bool hasBestProbe = false;
                    ulong probeHash = strikeHash;
                    for (int probe = 0; probe < ElevationProbesPerSector; probe++)
                    {
                        probeHash = EcoDeterministicHash.Mix64(probeHash + 0x517CC1B727220A95UL + 0x9E3779B97F4A7C15UL);
                        Fraction offsetX = Fraction.Of((long)((probeHash >> 11) & 0xFFFFFUL)) * InvTwentyBitScale;
                        Fraction offsetZ = Fraction.Of((long)((probeHash >> 32) & 0xFFFFFUL)) * InvTwentyBitScale;
                        Meter candidateX = SectorSpanMeters * (Fraction.Of(sectorX) + ProbeMarginFrac + offsetX * ProbeSpanFrac);
                        Meter candidateZ = SectorSpanMeters * (Fraction.Of(sectorZ) + ProbeMarginFrac + offsetZ * ProbeSpanFrac);
                        Meter candidateElevAsl = terrain.Geology.SampleEffectiveAslMeters(
                            terrain.SampleMacroElevationMeters(candidateX, candidateZ));
                        if (!hasBestProbe || candidateElevAsl > bestElevationAsl)
                        {
                            hasBestProbe = true;
                            bestElevationAsl = candidateElevAsl;
                            bestX = candidateX;
                            bestZ = candidateZ;
                        }
                    }

                    Meter probeDistance = Meter.Hypot(bestX - centerXMeters, bestZ - centerZMeters);
                    if (probeDistance < MinStrikeRadiusMeters || probeDistance > MaxStrikeRadiusMeters)
                        continue;

                    ulong polarityHash = EcoDeterministicHash.Mix64((strikeHash ^ 0xA24BAED4963EE407UL) + 0x9E3779B97F4A7C15UL);
                    bool isPositiveCloudToGround = EcoDeterministicHash.ToUnitFraction(polarityHash) < positiveCgFrac;
                    int currentSalt = unchecked((int)(polarityHash ^ (polarityHash >> 32)));
                    CurrentKiloAmps peakCurrentKiloAmps = RockiesWeatherModel.SampleLightningPeakCurrentKiloAmps(
                        terrain.Seed, currentSalt, isPositiveCloudToGround);
                    Fraction flashIntensityFrac = (MinFlashIntensityFrac
                        + (peakCurrentKiloAmps / FlashBrightnessScaleKiloAmps) * FlashIntensityRangeFrac)
                        .LimitTo(MinFlashIntensityFrac, Fraction.One);

                    candidates ??= new List<EcoLightningStrikeEvent>(4);
                    candidates.Add(new EcoLightningStrikeEvent(
                        strikeId: strikeHash != 0UL ? strikeHash : 1UL,
                        worldTime: slotTime,
                        subX: WorldGrid.WorldToCoord(WorldGridLevel.L3, bestX),
                        subZ: WorldGrid.WorldToCoord(WorldGridLevel.L3, bestZ),
                        worldXMeters: bestX,
                        worldZMeters: bestZ,
                        strikeHeightMeters: Meter.Zero,
                        hitTreeStableId: 0UL,
                        felledTree: false,
                        scarredSnag: false,
                        peakCurrentKiloAmps: peakCurrentKiloAmps,
                        flashIntensityFrac: flashIntensityFrac));
                }
            }
        }

        if (candidates is null || candidates.Count == 0)
            return 0;

        if (candidates.Count > 1)
        {
            candidates.Sort(static (a, b) =>
            {
                int timeCmp = a.WorldTime.CompareTo(b.WorldTime);
                return timeCmp != 0 ? timeCmp : a.StrikeId.CompareTo(b.StrikeId);
            });
        }

        if (candidates.Count > maxEvents)
            candidates.RemoveRange(maxEvents, candidates.Count - maxEvents);

        for (int i = 0; i < candidates.Count; i++)
            eventsOut.Add(candidates[i]);

        return candidates.Count;
    }
}
