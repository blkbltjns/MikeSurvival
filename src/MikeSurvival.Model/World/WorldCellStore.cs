using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Persistent state of one L3 (54 m x 54 m) unified cell view backed by <see cref="EcohydrologyField"/> and geological landmarks.</summary>
public sealed class CellState
{
    private volatile List<WorldFeature> _features = new();
    private volatile int _version = 1;
    private volatile int _ecoFeatureRevision;
    private readonly object _lock = new();

    internal object SyncRoot => _lock;
    public CellCoord Coord { get; }
    public IReadOnlyList<WorldFeature> Features => _features;

    public int Version
    {
        get => _version;
        internal set => _version = value;
    }

    internal bool IsEcoBacked { get; set; }

    internal int EcoFeatureRevision
    {
        get => _ecoFeatureRevision;
        set => _ecoFeatureRevision = value;
    }

    public CellState(CellCoord coord)
    {
        Coord = coord;
    }

    internal CellState(CellCoord coord, List<WorldFeature> initialFeatures, bool isEcoBacked, int ecoFeatureRevision)
    {
        Coord = coord;
        _features = initialFeatures;
        IsEcoBacked = isEcoBacked;
        _ecoFeatureRevision = ecoFeatureRevision;
    }

    public void AddFeature(WorldFeature feature)
    {
        if (feature is null) throw new ArgumentNullException(nameof(feature));
        lock (_lock)
        {
            var next = new List<WorldFeature>(_features.Count + 1);
            next.AddRange(_features);
            next.Add(feature);
            _features = next;
            _version++;
        }
    }

    internal IReadOnlyList<WorldFeature> SnapshotFeaturesLocked() => _features;

    internal void PublishFeaturesLocked(List<WorldFeature> nextFeatures)
    {
        _features = nextFeatures;
    }

    public Dictionary<string, object> ToDictionary()
    {
        List<WorldFeature> snapshot;
        bool isEcoBacked;
        int ecoRev;
        lock (_lock)
        {
            snapshot = _features;
            isEcoBacked = IsEcoBacked;
            ecoRev = _ecoFeatureRevision;
        }
        var list = new List<Dictionary<string, object>>(snapshot.Count);
        for (int i = 0; i < snapshot.Count; i++)
            list.Add(snapshot[i].ToDictionary());
        return new()
        {
            ["CellX"] = Coord.CellX,
            ["CellZ"] = Coord.CellZ,
            ["IsEcoBacked"] = isEcoBacked,
            ["EcoFeatureRevision"] = ecoRev,
            ["Features"] = list,
        };
    }

    public static CellState FromDictionary(Dictionary<string, object> d)
    {
        // Legacy "DetailLevel" / "Detail" and "ZoneSummary" keys are ignored for backward compatibility.
        var coord = new CellCoord(
            SaveCodec.ReadInt32OrDefault(d, "CellX", 0),
            SaveCodec.ReadInt32OrDefault(d, "CellZ", 0));
        var features = new List<WorldFeature>();
        foreach (var item in SaveCodec.ReadDictionaryList(d, "Features"))
            features.Add(WorldFeature.FromDictionary(item));
        return new CellState(
            coord,
            features,
            SaveCodec.ReadBooleanOrDefault(d, "IsEcoBacked", false),
            SaveCodec.ReadInt32OrDefault(d, "EcoFeatureRevision", 0));
    }
}

/// <summary>
/// Store of L3 (54 m x 54 m) cell feature snapshots backed directly by <see cref="TerrainField.Ecohydrology"/>
/// (history-grown trees, snags, fallen logs, and woody shrubs), deterministic geological boulders/overhangs,
/// trail cairns, and persisted player/test fixture features.
/// </summary>
public sealed class WorldCellStore
{
    /// <summary>Side length of one square L3 (54 m) unified cell in meters.</summary>
    public static Meter CellSizeMeters { get; } = WorldGrid.L3Meters;

    private readonly ConcurrentDictionary<CellCoord, CellState> _cells = new();
    private readonly object _commitLock = new();
    private int _revision;

    public int CommittedCount => _cells.Count;
    public int Revision => Volatile.Read(ref _revision);

    public bool TryGet(CellCoord coord, out CellState? state)
        => _cells.TryGetValue(coord, out state);

    /// <summary>Stores or updates an L3 (54 m) cell feature snapshot (including player or test fixture cells).</summary>
    public void Commit(CellState state)
    {
        if (state is null) throw new ArgumentNullException(nameof(state));
        lock (_commitLock)
        {
            int nextVersion = _cells.TryGetValue(state.Coord, out CellState? existing)
                ? existing.Version + 1
                : 1;
            lock (state.SyncRoot)
            {
                state.Version = nextVersion;
            }
            _cells[state.Coord] = state;
            Interlocked.Increment(ref _revision);
        }
    }

    /// <summary>Locks close-up inspection findings onto a committed feature permanently.</summary>
    public void RecordInspection(CellCoord coord, string featureId, string detail,
        MassKg dryFuelKg, MassKg dampFuelKg, Fraction windShelterFrac,
        Fraction rainShelterFrac, VolumeL waterYieldL)
    {
        if (!_cells.TryGetValue(coord, out CellState? cell)) return;
        lock (cell.SyncRoot)
        {
            IReadOnlyList<WorldFeature> snapshot = cell.SnapshotFeaturesLocked();
            for (int i = 0; i < snapshot.Count; i++)
            {
                WorldFeature f = snapshot[i];
                if (!string.Equals(f.Id, featureId, StringComparison.Ordinal)) continue;

                WorldFeature cloned = f.Clone();
                cloned.IsInspected = true;
                cloned.InspectionDetail = detail;
                cloned.DryFuelKg = dryFuelKg;
                cloned.DampFuelKg = dampFuelKg;
                cloned.WindShelterFrac = windShelterFrac.Limit01();
                cloned.RainShelterFrac = rainShelterFrac.Limit01();
                cloned.WaterYieldL = waterYieldL;

                var next = new List<WorldFeature>(snapshot);
                next[i] = cloned;
                cell.PublishFeaturesLocked(next);
                cell.Version++;
                Interlocked.Increment(ref _revision);
                return;
            }
        }
    }

    /// <summary>
    /// Returns an existing L3 (54 m) cell view (re-syncing ecohydrology features if felled/recruited)
    /// or builds one directly from <see cref="TerrainField.GetCellFeatures"/> + deterministic geological landmarks.
    /// </summary>
    public CellState GetOrCreateProcedural(TerrainField terrain, CellCoord coord)
    {
        if (_cells.TryGetValue(coord, out CellState? existing))
        {
            SyncEcoFeaturesIfStale(terrain, existing);
            return existing;
        }
        CellState built = WorldCellFeatureProjector.BuildEcoCellState(terrain, coord);
        CellState? raced = null;
        lock (_commitLock)
        {
            if (!_cells.TryGetValue(coord, out raced))
            {
                lock (built.SyncRoot)
                {
                    built.Version = 1;
                }
                _cells[coord] = built;
                Interlocked.Increment(ref _revision);
                return built;
            }
        }
        SyncEcoFeaturesIfStale(terrain, raced);
        return raced;
    }

    /// <summary>Pre-builds any missing L3 (54 m) cells in <paramref name="coords"/> in parallel, commits them deterministically,
    /// and refreshes any already-cached cells whose ecohydrology revision has advanced.</summary>
    public void EnsureProceduralBatch(TerrainField terrain, IReadOnlyList<CellCoord> coords)
    {
        if (coords == null || coords.Count == 0)
            return;
        var missing = new List<CellCoord>(coords.Count);
        var seen = new HashSet<CellCoord>();
        for (int i = 0; i < coords.Count; i++)
        {
            CellCoord c = coords[i];
            if (!seen.Add(c))
                continue;
            if (_cells.TryGetValue(c, out CellState? existing))
                SyncEcoFeaturesIfStale(terrain, existing);
            else
                missing.Add(c);
        }
        if (missing.Count == 0)
            return;
        if (missing.Count == 1)
        {
            GetOrCreateProcedural(terrain, missing[0]);
            return;
        }
        var built = new CellState[missing.Count];
        Parallel.For(0, missing.Count, i => built[i] = WorldCellFeatureProjector.BuildEcoCellState(terrain, missing[i]));
        lock (_commitLock)
        {
            for (int i = 0; i < built.Length; i++)
            {
                CellState item = built[i];
                if (_cells.ContainsKey(item.Coord))
                    continue;
                lock (item.SyncRoot)
                {
                    item.Version = 1;
                }
                _cells[item.Coord] = item;
                Interlocked.Increment(ref _revision);
            }
        }
    }

    /// <summary>
    /// Refreshes the ecohydrology-sourced trees, shrubs, and fallen logs inside an eco-backed
    /// <see cref="CellState"/> whenever <see cref="EcoCellFeaturesView.CellFeatureRevision"/> advances
    /// (for example after player tree felling or gap recruitment), preserving geological rocks and fixtures
    /// via copy-on-write list swap so concurrent readers never observe partial mutations.
    /// </summary>
    public bool SyncEcoFeaturesIfStale(TerrainField terrain, CellState cell)
    {
        if (!cell.IsEcoBacked || !terrain.HasEcohydrologyCell(cell.Coord.CellX, cell.Coord.CellZ))
            return false;

        EcoCellFeaturesView peek = terrain.GetCellFeatures(cell.Coord.CellX, cell.Coord.CellZ, materializeIfCompacted: false);
        if (peek.CellFeatureRevision == cell.EcoFeatureRevision)
            return false;

        EcoCellFeaturesView eco = terrain.GetCellFeatures(cell.Coord.CellX, cell.Coord.CellZ, materializeIfCompacted: true);

        lock (cell.SyncRoot)
        {
            if (eco.CellFeatureRevision == cell.EcoFeatureRevision)
                return false;

            IReadOnlyList<WorldFeature> prev = cell.SnapshotFeaturesLocked();
            var next = new List<WorldFeature>(prev.Count);
            List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>? centerSecondaryObstacles = null;
            Dictionary<ulong, WorldFeature>? inspectedByStableId = null;
            for (int i = 0; i < prev.Count; i++)
            {
                WorldFeature pf = prev[i];
                if (pf.EcoStableId == 0UL)
                {
                    next.Add(pf);
                    if (pf.Kind == FeatureKind.Boulder
                        && (pf.Id.Contains("_slag_", StringComparison.Ordinal)
                            || pf.Id.Contains("_till_", StringComparison.Ordinal)))
                    {
                        centerSecondaryObstacles ??= new List<(Meter XMeters, Meter ZMeters, Meter RadiusMeters)>();
                        centerSecondaryObstacles.Add((pf.XMeters, pf.ZMeters, pf.RadiusMeters));
                    }
                }
                else if (pf.IsInspected)
                {
                    inspectedByStableId ??= new Dictionary<ulong, WorldFeature>();
                    inspectedByStableId[pf.EcoStableId] = pf;
                }
            }
            int ecoStartIndex = next.Count;
            WorldCellFeatureProjector.AppendEcoCellFeatures(
                terrain,
                cell.Coord,
                next,
                in eco,
                primaryRockObstacles: null,
                secondaryRockObstacles: centerSecondaryObstacles);
            if (inspectedByStableId is not null)
            {
                for (int i = ecoStartIndex; i < next.Count; i++)
                {
                    WorldFeature nf = next[i];
                    if (nf.EcoStableId != 0UL && inspectedByStableId.TryGetValue(nf.EcoStableId, out WorldFeature? prior))
                    {
                        nf.IsInspected = true;
                        nf.InspectionDetail = prior.InspectionDetail;
                        nf.DryFuelKg = prior.DryFuelKg;
                        nf.DampFuelKg = prior.DampFuelKg;
                        nf.WindShelterFrac = prior.WindShelterFrac;
                        nf.RainShelterFrac = prior.RainShelterFrac;
                        nf.WaterYieldL = prior.WaterYieldL;
                    }
                }
            }
            cell.PublishFeaturesLocked(next);
            cell.EcoFeatureRevision = eco.CellFeatureRevision;
            cell.Version++;
            Interlocked.Increment(ref _revision);
            return true;
        }
    }

    /// <summary>Finds the nearest committed feature within <paramref name="maxRangeMeters"/> of (<paramref name="xMeters"/>, <paramref name="zMeters"/>).</summary>
    public (CellCoord Coord, WorldFeature Feature, Meter DistanceMeters)? FindNearestFeature(
        Meter xMeters, Meter zMeters, Meter maxRangeMeters)
    {
        if (!maxRangeMeters.IsFinite() || maxRangeMeters <= Meter.Zero)
            return null;

        Fraction maxRange = maxRangeMeters.Meters();
        Fraction bestDistSq = maxRange * maxRange;

        int minCx = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters - maxRangeMeters);
        int maxCx = WorldGrid.WorldToCoord(WorldGridLevel.L3, xMeters + maxRangeMeters);
        int minCz = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters - maxRangeMeters);
        int maxCz = WorldGrid.WorldToCoord(WorldGridLevel.L3, zMeters + maxRangeMeters);

        (CellCoord, WorldFeature, Meter)? best = null;
        for (int cz = minCz; cz <= maxCz; cz++)
        {
            for (int cx = minCx; cx <= maxCx; cx++)
            {
                var c = new CellCoord(cx, cz);
                if (!_cells.TryGetValue(c, out CellState? cell)) continue;
                IReadOnlyList<WorldFeature> features = cell.Features;
                for (int i = 0; i < features.Count; i++)
                {
                    WorldFeature f = features[i];
                    Fraction fx = (f.XMeters - xMeters).Meters();
                    Fraction fz = (f.ZMeters - zMeters).Meters();
                    Fraction d2 = fx * fx + fz * fz;
                    if (d2 <= bestDistSq)
                    {
                        bestDistSq = d2;
                        best = (c, f, Meter.Meters(d2.Sqrt()));
                    }
                }
            }
        }
        return best;
    }

    public Dictionary<string, object> ToDictionary()
    {
        var cells = new List<CellState>(_cells.Values);
        cells.Sort((a, b) =>
        {
            int cmpZ = a.Coord.CellZ.CompareTo(b.Coord.CellZ);
            return cmpZ != 0 ? cmpZ : a.Coord.CellX.CompareTo(b.Coord.CellX);
        });
        var list = new List<Dictionary<string, object>>(cells.Count);
        for (int i = 0; i < cells.Count; i++)
            list.Add(cells[i].ToDictionary());
        return new() { ["Cells"] = list };
    }

    public static WorldCellStore FromDictionary(Dictionary<string, object> d)
    {
        var store = new WorldCellStore();
        foreach (var item in SaveCodec.ReadDictionaryList(d, "Cells"))
            store.Commit(CellState.FromDictionary(item));
        return store;
    }

    public static Meter RockFootprintRadiusMeters(WorldFeature feature)
        => WorldCellFeatureProjector.RockFootprintRadiusMeters(feature);

    public static Meter EstimateTreeTrunkClearanceRadiusMeters(Meter heightMeters)
        => WorldCellFeatureProjector.EstimateTreeTrunkClearanceRadiusMeters(heightMeters);

    public static bool IsSiteClearOfWaterForWoody(TerrainField terrain, Meter xMeters, Meter zMeters, bool isRiparianShrub = false)
        => WorldCellFeatureProjector.IsSiteClearOfWaterForWoody(terrain, xMeters, zMeters, isRiparianShrub);

    public static bool IsAspenSiteClearOfRockslide(TerrainField terrain, Meter xMeters, Meter zMeters)
        => WorldCellFeatureProjector.IsAspenSiteClearOfRockslide(terrain, xMeters, zMeters);

    internal static void AppendDepositFeatures(StageBL3Container page, List<WorldFeature> features,
        List<(Meter XMeters, Meter ZMeters, Meter RockRadiusMeters)> placedLandmarks)
        => WorldCellFeatureProjector.AppendDepositFeatures(page, features, placedLandmarks);

    internal static void AppendDeadwoodFeatures(CellCoord coord, List<WorldFeature> destination, in EcoCellFeaturesView eco)
        => WorldCellFeatureProjector.AppendDeadwoodFeatures(coord, destination, in eco);

    internal static Meter SamplePreHoloceneSurfaceMeters(TerrainField terrain, Meter xMeters, Meter zMeters)
        => WorldCellFeatureProjector.SamplePreHoloceneSurfaceMeters(terrain, xMeters, zMeters);
}
