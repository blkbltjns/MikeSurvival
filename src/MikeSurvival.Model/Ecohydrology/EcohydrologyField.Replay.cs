using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace MikeSurvival.Model;

public sealed partial class EcohydrologyField
{
    private static readonly Comparison<PlayerFellingStamp> FellingStampComparison = static (a, b) =>
    {
        int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
            ? 0
            : (a.WorldTime < b.WorldTime ? -1 : 1);
        return cmp != 0 ? cmp : a.TreeStableId.CompareTo(b.TreeStableId);
    };

    private static readonly Comparison<PlayerStickPickupStamp> StickPickupStampComparison = static (a, b) =>
    {
        int cmp = a.WorldTime.Seconds() == b.WorldTime.Seconds()
            ? 0
            : (a.WorldTime < b.WorldTime ? -1 : 1);
        return cmp != 0 ? cmp : a.StickStableId.CompareTo(b.StickStableId);
    };

    private static readonly Comparison<EcoStump> StumpIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);
    private static readonly Comparison<EcoFallenLog> LogIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);
    private static readonly Comparison<EcoStick> StickIdComparison = static (a, b) => a.StableId.CompareTo(b.StableId);

    /// <summary>
    /// Ensures a cell is materialized; if previously compacted outside render range, restores its
    /// deterministic baseline from <see cref="HistoricalWindow"/> or <see cref="WorldSeed"/> and replays
    /// cleanly to its <see cref="EcohydrologySubCellState.LastUpdatedWorldTimeSeconds"/> with persisted stamps.
    /// </summary>
    public EcohydrologySubCellState EnsureMaterialized(
        int subX,
        int subZ,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null)
    {
        var key = (subX, subZ);
        while (true)
        {
            EcohydrologySubCellState cell = GetOrSpinUpCell(subX, subZ);
            WorldTimeSeconds targetTime;
            WorldTimeSeconds? immediateWatermark;
            lock (cell)
            {
                if (!cell.IsCompacted)
                    return cell;
                targetTime = cell.LastUpdatedWorldTimeSeconds;
                immediateWatermark = cell.ImmediateStampWatermark;
            }

            (WorldTimeSeconds wyStart, EcoMetTickSampler defaultSampler, Func<Meter, Meter, UnifiedCell2mClimateSummary>? climateProvider, int configGen) = SnapshotConfig();
            EcoMetTickSampler activeSampler = metSampler ?? defaultSampler;
            EcoConvectiveLightningProvider? convectiveProvider = Volatile.Read(ref _convectiveLightningProvider);
            EcohydrologySubCellState rebuilt = HistoricalWindow?.Restore(subX, subZ)
                ?? SpinBaseline(subX, subZ, wyStart, climateProvider);

            PlayerFellingStamp[] stamps = GetFellingStampsForCell(subX, subZ);
            PlayerStickPickupStamp[] stickStamps = GetStickPickupStampsForCell(subX, subZ);
            EcoLightningStrikeStamp[] lightningStamps = GetLightningStrikeStampsForCell(subX, subZ);

            bool hasStampsAtOrBeforeTarget = HasStampAtOrBefore(stamps, targetTime, static s => s.WorldTime)
                || HasStampAtOrBefore(stickStamps, targetTime, static s => s.WorldTime)
                || HasStampAtOrBefore(lightningStamps, targetTime, static s => s.WorldTime);

            if (targetTime > wyStart || hasStampsAtOrBeforeTarget)
            {
                EcoSiteCondition coreSite = rebuilt.CoreSiteCondition;
                ReplayToWorldTime(
                    rebuilt, _worldSeed, in coreSite, wyStart, targetTime,
                    stamps, drySummerSpell, groundwaterBuffered, activeSampler, stickStamps, lightningStamps,
                    _stemPlacementFilter, convectiveProvider, _siteSampler);
            }

            if (immediateWatermark.HasValue && immediateWatermark.Value > targetTime)
            {
                ApplyImmediateAheadOfClockStamps(
                    rebuilt, _worldSeed, targetTime, immediateWatermark.Value, stamps, stickStamps, lightningStamps);
                rebuilt.ImmediateStampWatermark = immediateWatermark;
            }

            lock (cell)
            {
                if (Volatile.Read(ref _configGeneration) == configGen
                    && cell.IsCompacted
                    && _cells.TryGetValue(key, out EcohydrologySubCellState? current)
                    && ReferenceEquals(current, cell))
                {
                    rebuilt.CellFeatureRevision = Math.Max(rebuilt.CellFeatureRevision, cell.CellFeatureRevision);
                    _cells[key] = rebuilt;
                    return rebuilt;
                }
            }

            if (_cells.TryGetValue(key, out EcohydrologySubCellState? winner) && !winner.IsCompacted)
                return winner;
        }
    }

    /// <summary>Persists a player tree felling stamp and mutates the materialized cell immediately.</summary>
    public bool ApplyPlayerFelling(int subX, int subZ, PlayerFellingStamp stamp)
    {
        var key = (subX, subZ);
        bool applied = WithMaterializedCellLock(subX, subZ, cell =>
        {
            if (!ApplyPlayerFelling(cell, stamp, _worldSeed))
                return false;

            if (stamp.WorldTime > cell.LastUpdatedWorldTimeSeconds
                && (!cell.ImmediateStampWatermark.HasValue || stamp.WorldTime > cell.ImmediateStampWatermark.Value))
            {
                cell.ImmediateStampWatermark = stamp.WorldTime;
            }
            AddSortedStamp(_fellingStamps, key, stamp, FellingStampComparison);
            return true;
        });

        if (applied)
            Interlocked.Increment(ref _globalCellFeatureRevision);
        return applied;
    }

    /// <summary>Persists a player stick-pickup stamp and removes the <see cref="EcoStick"/> immediately.</summary>
    public bool ApplyPlayerStickPickup(int subX, int subZ, PlayerStickPickupStamp stamp)
    {
        var key = (subX, subZ);
        bool applied = WithMaterializedCellLock(subX, subZ, cell =>
        {
            if (!ApplyPlayerStickPickup(cell, stamp))
                return false;

            if (stamp.WorldTime > cell.LastUpdatedWorldTimeSeconds
                && (!cell.ImmediateStampWatermark.HasValue || stamp.WorldTime > cell.ImmediateStampWatermark.Value))
            {
                cell.ImmediateStampWatermark = stamp.WorldTime;
            }
            AddSortedStamp(_stickPickupStamps, key, stamp, StickPickupStampComparison);
            return true;
        });

        if (applied)
            Interlocked.Increment(ref _globalCellFeatureRevision);
        return applied;
    }

    /// <summary>
    /// Restores all loaded cells back to their immutable water-year start <see cref="EcoSpinupBaseline"/>
    /// (and drops compacted entries so they re-materialize cleanly at the water-year start)
    /// when a backward season or calendar jump resets the coupled hydrology timeline.
    /// </summary>
    public void ResetLoadedCellsToWaterYearBaseline()
    {
        bool anyRestored = false;
        foreach (KeyValuePair<(int SubX, int SubZ), EcohydrologySubCellState> kvp in _cells)
        {
            EcohydrologySubCellState cell = kvp.Value;
            bool needCheckReplacement = false;
            lock (cell)
            {
                if (!cell.IsCompacted && cell.Baseline is not null)
                {
                    RestoreToBaseline(cell);
                    anyRestored = true;
                }
                else if (cell.IsCompacted)
                {
                    if (((ICollection<KeyValuePair<(int SubX, int SubZ), EcohydrologySubCellState>>)_cells).Remove(kvp))
                        anyRestored = true;
                    else
                        needCheckReplacement = true;
                }
            }

            if (needCheckReplacement && _cells.TryGetValue(kvp.Key, out EcohydrologySubCellState? replacement))
            {
                lock (replacement)
                {
                    if (!replacement.IsCompacted && replacement.Baseline is not null)
                    {
                        RestoreToBaseline(replacement);
                        anyRestored = true;
                    }
                    else if (replacement.IsCompacted
                        && ((ICollection<KeyValuePair<(int SubX, int SubZ), EcohydrologySubCellState>>)_cells).Remove(
                            new KeyValuePair<(int SubX, int SubZ), EcohydrologySubCellState>(kvp.Key, replacement)))
                    {
                        anyRestored = true;
                    }
                }
            }
        }
        if (anyRestored)
            Interlocked.Increment(ref _globalCellFeatureRevision);
    }

    /// <summary>
    /// Jumps a cell forward or backward to <paramref name="targetWorldTime"/> deterministically
    /// (restoring <see cref="EcoSpinupBaseline"/> on backward jumps and re-applying persisted
    /// felling stamps at or before <paramref name="targetWorldTime"/>).
    /// </summary>
    public EcoWaterEnergyAudit JumpCellToWorldTime(
        int subX,
        int subZ,
        WorldTimeSeconds targetWorldTime,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null)
    {
        (WorldTimeSeconds wyStart, EcoMetTickSampler defaultSampler, _, _) = SnapshotConfig();
        EcoMetTickSampler sampler = metSampler ?? defaultSampler;
        EcoConvectiveLightningProvider? convectiveProvider = Volatile.Read(ref _convectiveLightningProvider);
        PlayerFellingStamp[] stamps = GetFellingStampsForCell(subX, subZ);
        PlayerStickPickupStamp[] stickStamps = GetStickPickupStampsForCell(subX, subZ);
        EcoLightningStrikeStamp[] lightningStamps = GetLightningStrikeStampsForCell(subX, subZ);

        bool featureRevChanged = false;
        EcoWaterEnergyAudit audit = WithMaterializedCellLock(
            subX,
            subZ,
            cell =>
            {
                int revBefore = cell.CellFeatureRevision;
                EcoSiteCondition site = cell.CoreSiteCondition;
                EcoWaterEnergyAudit replayAudit = ReplayToWorldTime(
                    cell, _worldSeed, in site, wyStart, targetWorldTime,
                    stamps, drySummerSpell, groundwaterBuffered, sampler, stickStamps, lightningStamps,
                    _stemPlacementFilter, convectiveProvider, _siteSampler);
                featureRevChanged = cell.CellFeatureRevision != revBefore;
                return replayAudit;
            },
            drySummerSpell,
            groundwaterBuffered,
            sampler);

        if (featureRevChanged)
            Interlocked.Increment(ref _globalCellFeatureRevision);
        return audit;
    }

    /// <summary>Player fells a live tree by <see cref="EcoTree.StableId"/>, inserting an <see cref="EcoStump"/> and <see cref="EcoFallenLog"/>.</summary>
    public static bool ApplyPlayerFelling(EcohydrologySubCellState cell, PlayerFellingStamp stamp)
        => ApplyPlayerFelling(cell, stamp, 0UL);

    /// <summary>Player fells a live tree by <see cref="EcoTree.StableId"/>, inserting an <see cref="EcoStump"/> and <see cref="EcoFallenLog"/>.</summary>
    public static bool ApplyPlayerFelling(EcohydrologySubCellState cell, PlayerFellingStamp stamp, ulong worldSeed)
    {
        if (cell.Trees is null || cell.Stumps is null || cell.FallenLogs is null)
            throw new InvalidOperationException("Cannot apply player felling to a compacted cell; materialize first.");

        EcoTree[] trees = cell.Trees;
        int idx = -1;
        for (int i = 0; i < trees.Length; i++)
        {
            if (trees[i].StableId == stamp.TreeStableId && !trees[i].IsDead)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return false;

        EcoTree t = trees[idx];
        cell.Trees = RemoveAt(trees, idx);
        if (cell.TreeDroughtStress is Fraction[] stress && stress.Length == trees.Length)
            cell.TreeDroughtStress = RemoveAt(stress, idx);

        EcoStump[] nextStumps = new EcoStump[cell.Stumps.Length + 1];
        Array.Copy(cell.Stumps, nextStumps, cell.Stumps.Length);
        nextStumps[nextStumps.Length - 1] = new EcoStump
        {
            StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x57000001UL),
            SourceTreeStableId = t.StableId,
            FelledAtWorldTime = stamp.WorldTime,
            XMeters = t.XMeters,
            ZMeters = t.ZMeters,
            DbhMeters = t.DbhMeters,
            Guild = t.Guild,
            Species = t.Species,
            AgeAtDeathYears = t.AgeYears,
            RootDecayByte = 0,
        };
        Array.Sort(nextStumps, StumpIdComparison);
        cell.Stumps = nextStumps;

        EcoFallenLog[] nextLogs = new EcoFallenLog[cell.FallenLogs.Length + 1];
        Array.Copy(cell.FallenLogs, nextLogs, cell.FallenLogs.Length);
        var felledLog = new EcoFallenLog
        {
            StableId = EcoDeterministicHash.Mix64(t.StableId ^ 0x57000002UL),
            SourceTreeStableId = t.StableId,
            XMeters = t.XMeters,
            ZMeters = t.ZMeters,
            LengthMeters = t.HeightMeters * Fraction.Of(0.92),
            RadiusMeters = t.DbhMeters * Fraction.Of(0.5),
            FallYawRadians = stamp.FallYawRadians,
            DryFuelKg = t.WoodyBiomassKg * Fraction.Of(0.90),
            DampFuelKg = MassKg.Zero,
            DecayFrac = Fraction.Zero,
            WoodMoistureFrac = GreenWoodInitialMoistureFrac,
            Guild = t.Guild,
            Source = EcoFallenLogSource.PlayerFelled,
            DamageFlags = 0,
        };
        felledLog.RecordFall(in t, stamp.WorldTime);
        RebalanceLogFuelFromMoisture(ref felledLog);
        nextLogs[nextLogs.Length - 1] = felledLog;
        Array.Sort(nextLogs, LogIdComparison);
        cell.FallenLogs = nextLogs;

        AppendClampedSlashSticksToCell(
            cell, worldSeed, in felledLog, stamp.WorldTime.Days().FloorToLong(), cell.SoilSaturationFrac);

        cell.CellFeatureRevision++;
        RecomputeAggregates(cell);
        return true;
    }

    /// <summary>Player picks up a fallen stick by <see cref="EcoStick.StableId"/>, removing it and bumping <see cref="EcohydrologySubCellState.CellFeatureRevision"/>.</summary>
    public static bool ApplyPlayerStickPickup(EcohydrologySubCellState cell, PlayerStickPickupStamp stamp)
    {
        if (cell.Sticks is null)
            throw new InvalidOperationException("Cannot pick up stick from a compacted cell; materialize first.");

        EcoStick[] sticks = cell.Sticks;
        int idx = -1;
        for (int i = 0; i < sticks.Length; i++)
        {
            if (sticks[i].StableId == stamp.StickStableId)
            {
                idx = i;
                break;
            }
        }
        if (idx < 0) return false;

        cell.Sticks = RemoveAt(sticks, idx);
        cell.CellFeatureRevision++;
        return true;
    }

    /// <summary>Restores a cell cleanly to its immutable <see cref="EcoSpinupBaseline"/> at water-year start.</summary>
    public static void RestoreToBaseline(EcohydrologySubCellState cell)
    {
        EcoSpinupBaseline b = cell.Baseline ?? throw new InvalidOperationException("EcoSpinupBaseline missing.");
        cell.MarkMaterialized(
            (EcoTree[])b.Trees.Clone(),
            (EcoShrubPatch[])b.Shrubs.Clone(),
            (EcoFallenLog[])b.FallenLogs.Clone(),
            (EcoStick[])b.Sticks.Clone(),
            (EcoStump[])b.Stumps.Clone(),
            b);
        cell.GrassLiveBiomassKgPerM2 = b.GrassLiveBiomassKgPerM2;
        cell.GrassCuredBiomassKgPerM2 = b.GrassCuredBiomassKgPerM2;
        cell.GrassCuringFrac = b.GrassCuringFrac;
        cell.CanopyLiquidWaterMeters = Meter.Zero;
        cell.CanopySnowSweMeters = Meter.Zero;
        cell.GroundSweMeters = Meter.Zero;
        cell.RegolithDepthMeters = b.RegolithDepthMeters;
        cell.SubsurfaceWaterMeters = b.RegolithDepthMeters * (EcohydrologySubCellState.SoilPorosityFrac * b.InitialSoilSaturationFrac);
        cell.CoreSiteCondition = b.CoreSiteCondition;
        cell.GrowingDegreeDaysC = DegreeDaysC.Zero;
        cell.TimeSinceRainSeconds = WorldSeconds.Zero;
        cell.LastUpdatedWorldTimeSeconds = b.WaterYearStartWorldTime;
        cell.ImmediateStampWatermark = null;
        cell.CellFeatureRevision = Math.Max(1, cell.CellFeatureRevision + 1);
        ReadOnlySpan<EcoGuildSpec> specs = EcoGuildCatalog.Specs;
        for (int g = 0; g < EcohydrologySubCellState.GuildCount; g++)
        {
            ref readonly EcoGuildSpec sp = ref specs[g];
            cell.GuildPhenology[g] = (g == (int)PlantGuild.MeadowGrass || (sp.IsEvergreen && sp.WinterBranchRatio >= Fraction.One))
                ? Fraction.One
                : Fraction.Of(0.25);
        }
        RecomputeAggregates(cell);
    }

    private enum ReplayEventKind : byte
    {
        Felling = 0,
        StickPickup = 1,
        LightningStamp = 2,
        ScheduledStrike = 3,
    }

    private readonly struct ReplayEvent : IComparable<ReplayEvent>
    {
        public readonly WorldTimeSeconds WorldTime;
        public readonly ReplayEventKind Kind;
        public readonly int SequenceIndex;

        public ReplayEvent(WorldTimeSeconds worldTime, ReplayEventKind kind, int sequenceIndex)
        {
            WorldTime = worldTime;
            Kind = kind;
            SequenceIndex = sequenceIndex;
        }

        public int CompareTo(ReplayEvent other)
        {
            if (WorldTime != other.WorldTime)
                return WorldTime < other.WorldTime ? -1 : 1;
            int kindCmp = ((byte)Kind).CompareTo((byte)other.Kind);
            return kindCmp != 0 ? kindCmp : SequenceIndex.CompareTo(other.SequenceIndex);
        }
    }

    private static void ApplyChronologicalReplayEvents(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        WorldTimeSeconds windowStart,
        WorldTimeSeconds windowEnd,
        bool inclusiveEnd,
        IReadOnlyList<PlayerFellingStamp> fellingStamps,
        IReadOnlyList<PlayerStickPickupStamp> stickStamps,
        IReadOnlyList<EcoLightningStrikeStamp> lightningStamps,
        IReadOnlyList<EcoLightningStrikeStamp>? scheduledStrikes,
        List<ReplayEvent> eventScratch,
        bool inclusiveStart = true)
    {
        bool InWindow(WorldTimeSeconds wt)
            => (inclusiveStart ? wt >= windowStart : wt > windowStart)
            && (inclusiveEnd ? wt <= windowEnd : wt < windowEnd);

        eventScratch.Clear();
        for (int f = 0; f < fellingStamps.Count; f++)
        {
            WorldTimeSeconds wt = fellingStamps[f].WorldTime;
            if (InWindow(wt))
                eventScratch.Add(new ReplayEvent(wt, ReplayEventKind.Felling, f));
        }
        for (int f = 0; f < stickStamps.Count; f++)
        {
            WorldTimeSeconds wt = stickStamps[f].WorldTime;
            if (InWindow(wt))
                eventScratch.Add(new ReplayEvent(wt, ReplayEventKind.StickPickup, f));
        }
        for (int f = 0; f < lightningStamps.Count; f++)
        {
            WorldTimeSeconds wt = lightningStamps[f].WorldTime;
            if (InWindow(wt))
                eventScratch.Add(new ReplayEvent(wt, ReplayEventKind.LightningStamp, f));
        }
        if (scheduledStrikes is not null)
        {
            for (int f = 0; f < scheduledStrikes.Count; f++)
            {
                WorldTimeSeconds wt = scheduledStrikes[f].WorldTime;
                if (InWindow(wt))
                    eventScratch.Add(new ReplayEvent(wt, ReplayEventKind.ScheduledStrike, f));
            }
        }

        if (eventScratch.Count == 0)
            return;
        if (eventScratch.Count > 1)
            eventScratch.Sort();

        for (int i = 0; i < eventScratch.Count; i++)
        {
            ReplayEvent ev = eventScratch[i];
            switch (ev.Kind)
            {
                case ReplayEventKind.Felling:
                    ApplyPlayerFelling(cell, fellingStamps[ev.SequenceIndex], worldSeed);
                    break;
                case ReplayEventKind.StickPickup:
                    ApplyPlayerStickPickup(cell, stickStamps[ev.SequenceIndex]);
                    break;
                case ReplayEventKind.LightningStamp:
                {
                    EcoLightningStrikeStamp st = lightningStamps[ev.SequenceIndex];
                    if (cell.AppliedLightningStrikeHashes is null || !cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash))
                    {
                        ApplyLightningStrikeToCell(
                            cell,
                            worldSeed,
                            st.WorldTime,
                            st.StrikeHash,
                            st.PeakCurrentKiloAmps,
                            targetTreeStableId: st.TargetTreeStableId != 0UL ? st.TargetTreeStableId : null);
                    }
                    break;
                }
                case ReplayEventKind.ScheduledStrike:
                {
                    EcoLightningStrikeStamp st = scheduledStrikes![ev.SequenceIndex];
                    if (cell.Trees is not null && cell.Trees.Length > 0
                        && (cell.AppliedLightningStrikeHashes is null || !cell.AppliedLightningStrikeHashes.Contains(st.StrikeHash)))
                    {
                        ApplyLightningStrikeToCell(
                            cell, worldSeed, st.WorldTime, st.StrikeHash, st.PeakCurrentKiloAmps);
                    }
                    break;
                }
            }
        }
    }

    private static void ApplyImmediateAheadOfClockStamps(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        WorldTimeSeconds afterTimeExclusive,
        WorldTimeSeconds upToTimeInclusive,
        PlayerFellingStamp[] fellingStamps,
        PlayerStickPickupStamp[] stickStamps,
        EcoLightningStrikeStamp[] lightningStamps)
    {
        ApplyChronologicalReplayEvents(
            cell,
            worldSeed,
            windowStart: afterTimeExclusive,
            windowEnd: upToTimeInclusive,
            inclusiveEnd: true,
            fellingStamps,
            stickStamps,
            lightningStamps,
            scheduledStrikes: null,
            eventScratch: new List<ReplayEvent>(4),
            inclusiveStart: false);
    }

    /// <summary>
    /// Restores <paramref name="cell"/> to its <see cref="EcoSpinupBaseline"/> at <paramref name="waterYearStart"/>
    /// and replays daily steps forward to <paramref name="targetWorldTime"/>, applying all persisted
    /// <see cref="PlayerFellingStamp"/>, <see cref="PlayerStickPickupStamp"/>, and lightning strike events with
    /// <c>WorldTime &lt;= targetWorldTime</c> on their canonical day.
    /// </summary>
    public static EcoWaterEnergyAudit ReplayToWorldTime(
        EcohydrologySubCellState cell,
        ulong worldSeed,
        in EcoSiteCondition site,
        WorldTimeSeconds waterYearStart,
        WorldTimeSeconds targetWorldTime,
        IReadOnlyList<PlayerFellingStamp> fellingStamps,
        bool drySummerSpell = false,
        bool groundwaterBuffered = false,
        EcoMetTickSampler? metSampler = null,
        IReadOnlyList<PlayerStickPickupStamp>? stickPickupStamps = null,
        IReadOnlyList<EcoLightningStrikeStamp>? lightningStrikeStamps = null,
        Func<Meter, Meter, Meter, bool>? stemPlacementFilter = null,
        EcoConvectiveLightningProvider? convectiveLightningProvider = null,
        Func<Meter, Meter, EcoSiteCondition>? siteSampler = null)
    {
        if (targetWorldTime < waterYearStart)
            throw new ArgumentOutOfRangeException(nameof(targetWorldTime), "Target world time cannot precede water-year start.");

        EcoMetTickSampler sampler = metSampler ?? EcoClimatePhysics.SampleDeterministicTick;
        IReadOnlyList<PlayerStickPickupStamp> stickStamps = stickPickupStamps ?? Array.Empty<PlayerStickPickupStamp>();
        IReadOnlyList<EcoLightningStrikeStamp> lightningStamps = lightningStrikeStamps ?? Array.Empty<EcoLightningStrikeStamp>();

        RestoreToBaseline(cell);
        EcoWaterEnergyAudit audit = default;
        audit.InitialStorageMeters = cell.TotalWaterStorageMeters;

        WorldSeconds totalSpan = targetWorldTime - waterYearStart;
        int wholeDays = (totalSpan / SecondsPerDay).FloorToInt();

        List<EcoLightningStrikeStamp>? replayDayStrikes = null;
        List<ReplayEvent> eventScratch = new List<ReplayEvent>(8);
        for (int day = 0; day < wholeDays; day++)
        {
            WorldTimeSeconds dayStart = waterYearStart + SecondsPerDay * Fraction.Of(day);
            WorldTimeSeconds dayEnd = dayStart + SecondsPerDay;
            EcoMetTick met = SampleCanonicalDailyMet(sampler, worldSeed, dayStart, in site, drySummerSpell);
            long dayIndex = dayStart.Days().FloorToLong();

            // Interleave same-day player felling/stick stamps, persisted strike stamps, and the unified
            // convective block strike schedule chronologically by WorldTime BEFORE StepFastHydrology +
            // StepDailySlowEcology so intra-day causality and live-vs-replay state match bit-identically.
            int scheduledCount = 0;
            if (cell.Trees is not null && cell.Trees.Length > 0)
            {
                replayDayStrikes ??= new List<EcoLightningStrikeStamp>(4);
                scheduledCount = CollectScheduledCellDayStrikes(
                    cell, worldSeed, dayIndex, in site, in met, convectiveLightningProvider, replayDayStrikes);
            }
            ApplyChronologicalReplayEvents(
                cell,
                worldSeed,
                windowStart: dayStart,
                windowEnd: dayEnd,
                inclusiveEnd: false,
                fellingStamps,
                stickStamps,
                lightningStamps,
                scheduledCount > 0 ? replayDayStrikes : null,
                eventScratch);

            StepFastHydrology(cell, in site, in met, ref audit, groundwaterBuffered);
            // Multi-day replay steps against the cell's own day-by-day hydrology soil saturation.
            StepDailySlowEcology(cell, worldSeed, dayIndex, in site, in met, ref audit,
                skipDailyLightningRoll: true,
                local2mSoilSaturationProvider: null,
                stemPlacementFilter: stemPlacementFilter,
                convectiveLightningProvider: convectiveLightningProvider,
                siteSampler: siteSampler);
            cell.LastUpdatedWorldTimeSeconds = dayEnd;
        }

        // Apply any sub-day remainder or exact midnight-boundary stamps at targetWorldTime.
        WorldTimeSeconds afterWholeDays = waterYearStart + SecondsPerDay * Fraction.Of(wholeDays);
        if (targetWorldTime > afterWholeDays)
        {
            WorldSeconds remDt = targetWorldTime - afterWholeDays;
            int scheduledCount = 0;
            if (cell.Trees is not null && cell.Trees.Length > 0)
            {
                long partialDayIndex = afterWholeDays.Days().FloorToLong();
                EcoMetTick partialDayMet = convectiveLightningProvider is null
                    ? SampleCanonicalDailyMet(sampler, worldSeed, afterWholeDays, in site, drySummerSpell)
                    : default;
                replayDayStrikes ??= new List<EcoLightningStrikeStamp>(4);
                scheduledCount = CollectScheduledCellDayStrikes(
                    cell, worldSeed, partialDayIndex, in site, in partialDayMet, convectiveLightningProvider, replayDayStrikes);
            }
            ApplyChronologicalReplayEvents(
                cell,
                worldSeed,
                windowStart: afterWholeDays,
                windowEnd: targetWorldTime,
                inclusiveEnd: true,
                fellingStamps,
                stickStamps,
                lightningStamps,
                scheduledCount > 0 ? replayDayStrikes : null,
                eventScratch);

            EcoMetTick remMet = sampler(worldSeed, afterWholeDays, remDt, in site, drySummerSpell);
            StepFastHydrology(cell, in site, in remMet, ref audit, groundwaterBuffered);
            cell.LastUpdatedWorldTimeSeconds = targetWorldTime;
        }
        else
        {
            // Zero elapsed duration on exact boundary: apply persisted stamps at targetWorldTime without rolling new strikes.
            ApplyChronologicalReplayEvents(
                cell,
                worldSeed,
                windowStart: targetWorldTime,
                windowEnd: targetWorldTime,
                inclusiveEnd: true,
                fellingStamps,
                stickStamps,
                lightningStamps,
                scheduledStrikes: null,
                eventScratch);
        }

        audit.FinalStorageMeters = cell.TotalWaterStorageMeters;
        return audit;
    }

    private static bool HasStampAtOrBefore<T>(
        T[] stamps,
        WorldTimeSeconds targetTime,
        Func<T, WorldTimeSeconds> getTime)
    {
        for (int i = 0; i < stamps.Length; i++)
        {
            if (getTime(stamps[i]) <= targetTime)
                return true;
        }
        return false;
    }

    private T[] GetStamps<T>(Dictionary<(int SubX, int SubZ), List<T>> store, int subX, int subZ)
    {
        lock (_stampsLock)
        {
            return store.TryGetValue((subX, subZ), out List<T>? list)
                ? list.ToArray()
                : Array.Empty<T>();
        }
    }

    private void AddSortedStamp<T>(
        Dictionary<(int SubX, int SubZ), List<T>> store,
        (int SubX, int SubZ) key,
        T stamp,
        Comparison<T> comparison)
    {
        lock (_stampsLock)
        {
            if (!store.TryGetValue(key, out List<T>? list))
            {
                list = new List<T>(4);
                store[key] = list;
            }
            list.Add(stamp);
            if (list.Count > 1)
                list.Sort(comparison);
        }
    }

    private PlayerFellingStamp[] GetFellingStampsForCell(int subX, int subZ)
        => GetStamps(_fellingStamps, subX, subZ);

    private PlayerStickPickupStamp[] GetStickPickupStampsForCell(int subX, int subZ)
        => GetStamps(_stickPickupStamps, subX, subZ);

    internal EcoLightningStrikeStamp[] GetLightningStrikeStampsForCell(int subX, int subZ)
        => GetStamps(_lightningStrikeStamps, subX, subZ);

    private bool HasLightningStrikeStamp(int subX, int subZ, WorldTimeSeconds worldTime, ulong strikeHash)
    {
        lock (_stampsLock)
        {
            if (!_lightningStrikeStamps.TryGetValue((subX, subZ), out List<EcoLightningStrikeStamp>? list))
                return false;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].StrikeHash == strikeHash && list[i].WorldTime == worldTime)
                    return true;
            }
            return false;
        }
    }

    private void RecordLightningStrikeStamp(int subX, int subZ, EcoLightningStrikeStamp stamp)
    {
        lock (_stampsLock)
        {
            var key = (subX, subZ);
            if (!_lightningStrikeStamps.TryGetValue(key, out List<EcoLightningStrikeStamp>? list))
            {
                list = new List<EcoLightningStrikeStamp>(4);
                _lightningStrikeStamps[key] = list;
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].StrikeHash == stamp.StrikeHash && list[i].WorldTime == stamp.WorldTime)
                    return;
            }
            list.Add(stamp);
            if (list.Count > 1)
                list.Sort(StrikeStampComparer);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static EcoStick ClampStickToCell(EcoStick stick, Meter minX, Meter minZ, Meter maxX, Meter maxZ)
    {
        Meter eps = Meter.Create(0.05);
        stick.XMeters = stick.XMeters.LimitTo(minX + eps, maxX - eps);
        stick.ZMeters = stick.ZMeters.LimitTo(minZ + eps, maxZ - eps);
        return stick;
    }
}
