using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Grid index of a centered L3 (54 m x 54 m) unified simulation cell / world cell.</summary>
public readonly record struct CellCoord(int CellX, int CellZ)
{
    public static CellCoord FromWorld(Meter XMeters, Meter ZMeters)
    {
        int cx = WorldGrid.WorldToCoord(WorldGridLevel.L3, XMeters);
        int cz = WorldGrid.WorldToCoord(WorldGridLevel.L3, ZMeters);
        return new CellCoord(cx, cz);
    }

    public (Meter MinXMeters, Meter MinZMeters) OriginMeters()
        => (WorldGrid.CoordMinMeters(WorldGridLevel.L3, CellX), WorldGrid.CoordMinMeters(WorldGridLevel.L3, CellZ));

    public (Meter CenterXMeters, Meter CenterZMeters) CenterMeters()
        => (WorldGrid.CoordCenterMeters(WorldGridLevel.L3, CellX), WorldGrid.CoordCenterMeters(WorldGridLevel.L3, CellZ));
}

/// <summary>Physical feature archetypes projected from L3 (54 m) ecohydrology cells, geology, and player structures.</summary>
public enum FeatureKind
{
    ConiferTree,
    DeciduousTree,
    DeadfallLog,
    Boulder,
    RockOverhang,
    BrushPatch,
    TrailCairn = 7,
    AnimalSign,
    TreeStump,
    FallenStick,
}

/// <summary>Provenance of a committed L3 (54 m) cell feature snapshot.</summary>
public enum CellDetailLevel
{
    Procedural,
}

/// <summary>One concrete physical object committed into L3 (54 m) cell state, grounded on <see cref="TerrainField"/>.</summary>
public sealed class WorldFeature
{
    public string Id { get; set; } = "";
    public FeatureKind Kind { get; set; }
    public ulong EcoStableId { get; set; }
    public ulong SourceTreeStableId { get; set; }
    public PlantGuild? EcoGuild { get; set; }
    public Meter XMeters { get; set; } = Meter.Zero;
    public Meter ZMeters { get; set; } = Meter.Zero;
    public Fraction ScaleFrac { get; set; } = Fraction.One;
    public Meter HeightMeters { get; set; } = Meter.Create(2.0);
    public Meter LengthMeters { get; set; } = Meter.Zero;
    public Meter RadiusMeters { get; set; } = Meter.Zero;
    public Fraction YawRadians { get; set; } = Fraction.Zero;
    public Fraction LeanFrac { get; set; } = Fraction.Zero;
    public Fraction DeadnessFrac { get; set; } = Fraction.Zero;
    public byte DecayByte { get; set; }
    public Fraction WoodMoistureFrac { get; set; } = Fraction.Zero;
    public EcoFallenLogSource? FallCause { get; set; }
    public bool IsSnag { get; set; }
    public bool IsLightningScarred { get; set; }
    public bool IsLightningSplit { get; set; }
    public Meter BurialMeters { get; set; } = Meter.Zero;
    public Meter ExposedHeightMeters => HeightMeters - BurialMeters;
    public bool IsExhumedLagBoulder { get; set; }
    public bool IsDepositedRock { get; set; }
    public bool IsCharred => IsLightningScarred || IsLightningSplit;
    public Fraction WindShelterFrac { get; set; } = Fraction.Zero;
    public Fraction RainShelterFrac { get; set; } = Fraction.Zero;
    public MassKg DryFuelKg { get; set; } = MassKg.Zero;
    public MassKg DampFuelKg { get; set; } = MassKg.Zero;
    public VolumeL WaterYieldL { get; set; } = VolumeL.Zero;
    public string Summary { get; set; } = "";
    public bool IsInspected { get; set; }
    public string InspectionDetail { get; set; } = "";
    public Meter CrownRadiusMeters { get; set; } = Meter.Zero;

    public Dictionary<string, object> ToDictionary()
    {
        var d = new Dictionary<string, object>
        {
            ["Id"] = Id,
            ["Kind"] = Kind.ToString(),
            ["EcoStableId"] = EcoStableId,
            ["XMeters"] = XMeters.Meters(),
            ["ZMeters"] = ZMeters.Meters(),
            ["ScaleFrac"] = ScaleFrac,
            ["HeightMeters"] = HeightMeters.Meters(),
            ["LengthMeters"] = LengthMeters.Meters(),
            ["RadiusMeters"] = RadiusMeters.Meters(),
            ["YawRadians"] = YawRadians,
            ["LeanFrac"] = LeanFrac,
            ["DeadnessFrac"] = DeadnessFrac,
            ["DecayByte"] = DecayByte,
            ["WoodMoistureFrac"] = WoodMoistureFrac,
            ["IsSnag"] = IsSnag,
            ["IsLightningScarred"] = IsLightningScarred,
            ["IsLightningSplit"] = IsLightningSplit,
            ["IsDepositedRock"] = IsDepositedRock,
            ["BurialMeters"] = BurialMeters.Meters(),
            ["IsExhumedLagBoulder"] = IsExhumedLagBoulder,
            ["WindShelterFrac"] = WindShelterFrac,
            ["RainShelterFrac"] = RainShelterFrac,
            ["DryFuelKg"] = DryFuelKg.Kg(),
            ["DampFuelKg"] = DampFuelKg.Kg(),
            ["WaterYieldL"] = WaterYieldL.Litres(),
            ["Summary"] = Summary,
            ["IsInspected"] = IsInspected,
            ["InspectionDetail"] = InspectionDetail,
        };
        if (CrownRadiusMeters > Meter.Zero)
            d["CrownRadiusMeters"] = CrownRadiusMeters.Meters();
        if (SourceTreeStableId != 0UL)
            d["SourceTreeStableId"] = SourceTreeStableId;
        if (EcoGuild.HasValue)
            d["EcoGuild"] = EcoGuild.Value.ToString();
        if (FallCause.HasValue)
            d["FallCause"] = FallCause.Value.ToString();
        return d;
    }

    public static WorldFeature FromDictionary(Dictionary<string, object> d)
    {
        ulong stableId = d.TryGetValue("EcoStableId", out object? rawId) && rawId is not null
            ? Convert.ToUInt64(rawId)
            : 0UL;
        PlantGuild? guild = d.TryGetValue("EcoGuild", out object? rawGuild)
            && Enum.TryParse(Convert.ToString(rawGuild), out PlantGuild parsedGuild)
            ? parsedGuild
            : null;
        EcoFallenLogSource? fallCause = d.TryGetValue("FallCause", out object? rawCause)
            && Enum.TryParse(Convert.ToString(rawCause), out EcoFallenLogSource parsedCause)
            ? parsedCause
            : null;
        return new()
        {
            Id = Convert.ToString(d["Id"]) ?? "",
            Kind = Enum.TryParse(Convert.ToString(d["Kind"]), out FeatureKind k) ? k : FeatureKind.Boulder,
            EcoStableId = stableId,
            SourceTreeStableId = d.TryGetValue("SourceTreeStableId", out object? rawTreeId) && rawTreeId is not null
                ? Convert.ToUInt64(rawTreeId) : 0UL,
            EcoGuild = guild,
            XMeters = Meter.Meters(Num(d["XMeters"])),
            ZMeters = Meter.Meters(Num(d["ZMeters"])),
            ScaleFrac = Num(d["ScaleFrac"]),
            CrownRadiusMeters = d.TryGetValue("CrownRadiusMeters", out var crown) && crown is not null
                ? Meter.Meters(Num(crown)) : Meter.Zero,
            HeightMeters = Meter.Meters(Num(d["HeightMeters"])),
            LengthMeters = d.TryGetValue("LengthMeters", out object? rawLen) && rawLen is not null ? Meter.Meters(Num(rawLen)) : Meter.Zero,
            RadiusMeters = d.TryGetValue("RadiusMeters", out object? rawRad) && rawRad is not null ? Meter.Meters(Num(rawRad)) : Meter.Zero,
            YawRadians = Num(d["YawRadians"]),
            LeanFrac = Num(d["LeanFrac"]),
            DeadnessFrac = Num(d["DeadnessFrac"]),
            DecayByte = d.TryGetValue("DecayByte", out object? rawDecay) && rawDecay is not null ? Convert.ToByte(rawDecay) : (byte)0,
            WoodMoistureFrac = d.TryGetValue("WoodMoistureFrac", out object? rawMoist) && rawMoist is not null ? Num(rawMoist) : Fraction.Zero,
            FallCause = fallCause,
            IsSnag = d.TryGetValue("IsSnag", out object? rawSnag) && rawSnag is not null && Convert.ToBoolean(rawSnag),
            IsLightningScarred = d.TryGetValue("IsLightningScarred", out object? rawScar) && rawScar is not null && Convert.ToBoolean(rawScar),
            IsLightningSplit = d.TryGetValue("IsLightningSplit", out object? rawSplit) && rawSplit is not null && Convert.ToBoolean(rawSplit),
            IsDepositedRock = d.TryGetValue("IsDepositedRock", out var deposit) && Convert.ToBoolean(deposit),
            BurialMeters = d.TryGetValue("BurialMeters", out var burial) ? Meter.Meters(Num(burial)) : Meter.Zero,
            IsExhumedLagBoulder = d.TryGetValue("IsExhumedLagBoulder", out object? rawLag) && rawLag is not null && Convert.ToBoolean(rawLag),
            WindShelterFrac = Num(d["WindShelterFrac"]),
            RainShelterFrac = Num(d["RainShelterFrac"]),
            DryFuelKg = MassKg.Kg(Num(d["DryFuelKg"])),
            DampFuelKg = MassKg.Kg(Num(d["DampFuelKg"])),
            WaterYieldL = VolumeL.L(Num(d["WaterYieldL"])),
            Summary = Convert.ToString(d["Summary"]) ?? "",
            IsInspected = Convert.ToBoolean(d["IsInspected"]),
            InspectionDetail = Convert.ToString(d["InspectionDetail"]) ?? "",
        };
    }

    private static Fraction Num(object o) => o is Fraction f ? f : Fraction.Of(Convert.ToDouble(o));
}

/// <summary>Persistent state of one L3 (54 m × 54 m) unified cell view backed by <see cref="EcohydrologyField"/> and geological landmarks.</summary>
public sealed class CellState
{
    private volatile List<WorldFeature> _features = new();
    private volatile int _version = 1;
    private volatile int _ecoFeatureRevision;

    public CellCoord Coord { get; }
    public CellDetailLevel DetailLevel { get; set; }
    public string ZoneSummary { get; set; } = "";
    public List<WorldFeature> Features
    {
        get => _features;
        internal set => _features = value;
    }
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

    public CellState(CellCoord Coord, CellDetailLevel DetailLevel, string ZoneSummary = "")
    {
        this.Coord = Coord;
        this.DetailLevel = DetailLevel;
        this.ZoneSummary = ZoneSummary;
    }

    public Dictionary<string, object> ToDictionary()
    {
        List<WorldFeature> snapshot = Features;
        var list = new List<Dictionary<string, object>>(snapshot.Count);
        foreach (WorldFeature f in snapshot)
            list.Add(f.ToDictionary());
        return new()
        {
            ["CellX"] = Coord.CellX,
            ["CellZ"] = Coord.CellZ,
            ["DetailLevel"] = DetailLevel.ToString(),
            ["ZoneSummary"] = ZoneSummary,
            ["IsEcoBacked"] = IsEcoBacked,
            ["EcoFeatureRevision"] = EcoFeatureRevision,
            ["Features"] = list,
        };
    }

    public static CellState FromDictionary(Dictionary<string, object> d)
    {
        var coord = new CellCoord(Convert.ToInt32(d["CellX"]), Convert.ToInt32(d["CellZ"]));
        CellDetailLevel level = Enum.TryParse(Convert.ToString(d["DetailLevel"]), out CellDetailLevel parsed)
            ? parsed : CellDetailLevel.Procedural;
        var state = new CellState(coord, level, Convert.ToString(d["ZoneSummary"]) ?? "")
        {
            IsEcoBacked = d.TryGetValue("IsEcoBacked", out object? rawEco) && rawEco is not null && Convert.ToBoolean(rawEco),
            EcoFeatureRevision = d.TryGetValue("EcoFeatureRevision", out object? rawRev) && rawRev is not null ? Convert.ToInt32(rawRev) : 0,
        };
        if (d.TryGetValue("Features", out object? raw) && raw is IEnumerable<Dictionary<string, object>> items)
        {
            foreach (var item in items)
                state.Features.Add(WorldFeature.FromDictionary(item));
        }
        return state;
    }
}

/// <summary>
/// Store of L3 (54 m × 54 m) cell feature snapshots backed directly by <see cref="TerrainField.Ecohydrology"/>
/// (history-grown trees, snags, fallen logs, and woody shrubs), deterministic geological boulders/overhangs,
/// trail cairns, and persisted player/test fixture features.
/// </summary>
public sealed class WorldCellStore
{
    /// <summary>Side length of one square L3 (54 m) unified cell in metres.</summary>
    public static Meter CellSizeMeters { get; } = WorldGrid.L3Meters;

    private static readonly Fraction TwoPi = Fraction.Of(Math.PI * 2.0);
    private static readonly Fraction HashInvScale = Fraction.One / Fraction.Of((double)(1UL << 53));
    private static readonly Meter MaxAdjEcoTreeHeightMeters = Meter.Create(28.0);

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
        lock (_commitLock)
        {
            if (_cells.TryGetValue(state.Coord, out CellState? existing))
                state.Version = existing.Version + 1;
            else
                state.Version = 1;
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
        lock (cell)
        {
            List<WorldFeature> snapshot = cell.Features;
            foreach (WorldFeature f in snapshot)
            {
                if (!string.Equals(f.Id, featureId, StringComparison.Ordinal)) continue;
                f.IsInspected = true;
                f.InspectionDetail = detail;
                f.DryFuelKg = dryFuelKg;
                f.DampFuelKg = dampFuelKg;
                f.WindShelterFrac = windShelterFrac.Limit01();
                f.RainShelterFrac = rainShelterFrac.Limit01();
                f.WaterYieldL = waterYieldL;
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
        CellState built = BuildEcoCellState(terrain, coord);
        lock (_commitLock)
        {
            if (_cells.TryGetValue(coord, out CellState? raced))
            {
                SyncEcoFeaturesIfStale(terrain, raced);
                return raced;
            }
            built.Version = 1;
            _cells[coord] = built;
            Interlocked.Increment(ref _revision);
            return built;
        }
    }

    /// <summary>Pre-builds any missing L3 (54 m) cells in <paramref name="coords"/> in parallel and commits them deterministically.</summary>
    public void EnsureProceduralBatch(TerrainField terrain, IReadOnlyList<CellCoord> coords)
    {
        if (coords == null || coords.Count == 0)
            return;
        var missing = new List<CellCoord>(coords.Count);
        var seen = new HashSet<CellCoord>();
        for (int i = 0; i < coords.Count; i++)
        {
            CellCoord c = coords[i];
            if (!_cells.ContainsKey(c) && seen.Add(c))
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
        Parallel.For(0, missing.Count, i => built[i] = BuildEcoCellState(terrain, missing[i]));
        lock (_commitLock)
        {
            for (int i = 0; i < built.Length; i++)
            {
                CellState item = built[i];
                if (_cells.ContainsKey(item.Coord))
                    continue;
                item.Version = 1;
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

        lock (cell)
        {
            if (eco.CellFeatureRevision == cell.EcoFeatureRevision)
                return false;

            List<WorldFeature> prev = cell.Features;
            var next = new List<WorldFeature>(prev.Count);
            for (int i = 0; i < prev.Count; i++)
            {
                if (prev[i].EcoStableId == 0UL)
                    next.Add(prev[i]);
            }
            AppendEcoCellFeatures(terrain, cell.Coord, next, in eco);
            cell.Features = next;
            cell.EcoFeatureRevision = eco.CellFeatureRevision;
            cell.Version++;
            Interlocked.Increment(ref _revision);
            return true;
        }
    }

    /// <summary>Finds the nearest committed feature within MaxRangeMeters of (X, Z).</summary>
    public (CellCoord Coord, WorldFeature Feature, Meter DistanceMeters)? FindNearestFeature(
        Meter xMeters, Meter zMeters, Meter maxRangeMeters)
    {
        Fraction maxRange = maxRangeMeters.Meters();
        Fraction bestDistSq = maxRange * maxRange;

        CellCoord center = CellCoord.FromWorld(xMeters, zMeters);
        (CellCoord, WorldFeature, Meter)? best = null;

        for (int dz = -1; dz <= 1; dz++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                var c = new CellCoord(center.CellX + dx, center.CellZ + dz);
                if (!_cells.TryGetValue(c, out CellState? cell)) continue;
                foreach (WorldFeature f in cell.Features)
                {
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

    /// <summary>Builds a compact geological 3x3 L2 (18 m) grid summary of an L3 (54 m) cell.</summary>
    public string DescribeCellTelemetry(TerrainField terrain, CellCoord coord)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        Meter halfCell = WorldGrid.HalfSideMeters(WorldGridLevel.L2);
        Meter cellSpan = WorldGrid.L2Meters;

        Meter minE = Meter.Zero;
        Meter maxE = Meter.Zero;
        bool hasElev = false;
        string[,] cells = new string[3, 3];

        for (int iz = 0; iz < 3; iz++)
        {
            Meter zm = minZ + halfCell + cellSpan * Fraction.Of(iz);
            for (int ix = 0; ix < 3; ix++)
            {
                Meter xm = minX + halfCell + cellSpan * Fraction.Of(ix);
                Meter e = terrain.ElevationAt(xm, zm);
                GradePct s = terrain.SteepnessPctAt(xm, zm);
                string surf = terrain.SurfaceAt(xm, zm);

                if (!hasElev)
                {
                    minE = e;
                    maxE = e;
                    hasElev = true;
                }
                else
                {
                    minE = Meter.Min(minE, e);
                    maxE = Meter.Max(maxE, e);
                }
                cells[iz, ix] = $"[{surf} {e:0}m {s:0}%]";
            }
        }

        (Meter cx, Meter cz) = coord.CenterMeters();
        string aspect = terrain.AspectAt(cx, cz);

        var sb = new StringBuilder();
        sb.Append($"Cell ({coord.CellX},{coord.CellZ}), 54x54 m, aspect {aspect}, elev {minE:0.0}..{maxE:0.0} m.\n");
        sb.Append("3x3 terrain grid (18x18 m sub-cells, cols X=[0..18,18..36,36..54]):\n");
        string[] zLabels = { "Z 0..18:", "Z 18..36:", "Z 36..54:" };
        for (int iz = 0; iz < 3; iz++)
        {
            sb.Append(zLabels[iz]);
            for (int ix = 0; ix < 3; ix++)
            {
                sb.Append(' ');
                sb.Append(cells[iz, ix]);
            }
            if (iz < 2) sb.Append('\n');
        }
        return sb.ToString();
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
        if (d.TryGetValue("Cells", out object? raw) && raw is IEnumerable<Dictionary<string, object>> list)
        {
            foreach (var item in list)
                store.Commit(CellState.FromDictionary(item));
        }
        return store;
    }

    public static Meter RockFootprintRadiusMeters(WorldFeature feature)
    {
        if (feature.Kind == FeatureKind.Boulder) return feature.RadiusMeters;
        if (feature.Kind != FeatureKind.RockOverhang) return Meter.Zero;
        Meter height = Meter.Max(Meter.Create(2), feature.HeightMeters);
        return height * Fraction.Of(1.65) + Meter.Create(0.35) * Fraction.Max(Fraction.Of(0.5), feature.ScaleFrac);
    }

    public static Meter EstimateTreeTrunkClearanceRadiusMeters(Meter heightMeters)
        => Meter.Meters(Fraction.Max(Fraction.Of(0.45), Fraction.Of(0.146) * Fraction.Max(Fraction.One, heightMeters.Meters())));

    public static bool IsWaterOrCarvedBedForWoody(TerrainField terrain, Meter xm, Meter zm, bool isRiparianShrub = false)
        => isRiparianShrub
            ? !terrain.IsClearForRiparianPlant(xm, zm, Meter.Create(0.35))
            : !terrain.IsClearOfFluvialChannel(xm, zm, Meter.Create(1.0));

    public static bool IsAspenSiteClearOfRockslide(TerrainField terrain, Meter xm, Meter zm)
    {
        terrain.SampleSite(xm, zm, out _, out GradePct slopePct, out _, out string s0);
        if (s0 is "gravel" or "rock" or "snow" or "road" or "mud" or "sand")
            return false;
        if (slopePct >= GradePct.Pct(24.0))
            return false;

        Meter probe = Meter.Create(3.5);
        if (terrain.SurfaceAt(xm + probe, zm) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xm - probe, zm) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xm, zm + probe) is "gravel" or "rock") return false;
        if (terrain.SurfaceAt(xm, zm - probe) is "gravel" or "rock") return false;
        return true;
    }

    internal static void AppendDepositFeatures(StageBL3Container page, List<WorldFeature> features,
        List<(Meter X, Meter Z, Meter RockRadius)> placedLandmarks)
    {
        foreach (RockDeposit deposit in page.Rocks)
        {
            GeologyBuriedBoulder b = deposit.Block;
            features.Add(new WorldFeature
            {
                Id = $"rock_{b.Id:x}",
                Kind = FeatureKind.Boulder,
                IsDepositedRock = true,
                BurialMeters = b.BurialMeters,
                XMeters = b.XMeters,
                ZMeters = b.ZMeters,
                RadiusMeters = b.RadiusMeters,
                HeightMeters = b.HeightMeters,
                ScaleFrac = b.RadiusMeters / Meter.Create(0.75),
                YawRadians = deposit.Parent.StrikeRad.Radians(),
                WindShelterFrac = b.ExposedHeightMeters < Meter.Create(0.35) ? Fraction.Zero :
                    (b.ExposedHeightMeters / Meter.Create(1.95)).Limit01() * Fraction.Of(0.55),
                Summary = deposit.History.HasFlag(RockTransport.Bedload) ? "Stream-transported rock." :
                    deposit.History.HasFlag(RockTransport.Quarrying) ? "Glacial erratic." :
                    deposit.History.HasFlag(RockTransport.Rockfall) ? "Angular rockfall block." : "Detached joint block."
            });
            placedLandmarks.Add((b.XMeters, b.ZMeters, b.RadiusMeters));
        }
    }

    private static CellState BuildEcoCellState(TerrainField terrain, CellCoord coord)
    {
        (Meter minX, Meter minZ) = coord.OriginMeters();
        (Meter cx, Meter cz) = coord.CenterMeters();
        Meter size = CellSizeMeters;

        EcoCellFeaturesView eco = terrain.GetCellFeatures(coord.CellX, coord.CellZ);
        string centerSurf = terrain.SurfaceAt(cx, cz);
        Meter centerElev = terrain.ElevationAt(cx, cz);

        var cell = new CellState(coord, CellDetailLevel.Procedural,
            $"{centerSurf} slope around {centerElev:0} m elevation")
        {
            IsEcoBacked = true,
            EcoFeatureRevision = eco.CellFeatureRevision,
        };

        // 1. Project real history-grown EcoTree, EcoShrubPatch, EcoFallenLog, EcoStump, and EcoStick records directly.
        AppendEcoCellFeatures(terrain, coord, cell.Features, in eco);

        // Project solved deposits first. Incidental landmarks and shelter ledges
        // must clear the occupied ground and the active channel.
        ReadOnlySpan<EcoTree> ecoTrees = eco.Trees.Span;
        bool isHighAlpineRock = terrain.Geology.SampleEffectiveAslMeters(centerElev) >= Meter.Create(3520.0);
        int maxLandmarks = centerSurf == "snow" ? 12 : (centerSurf == "rock" || isHighAlpineRock) ? 18 : 14;
        int attempts = 64;
        int placed = 0;
        Meter landmarkMargin = Meter.Create(3.0);
        Meter landmarkSpan = size - Meter.Create(6.0);
        Fraction minLandmarkDistSq = Fraction.Of(9.0);
        Meter maxAdjTrunkRadius = EstimateTreeTrunkClearanceRadiusMeters(MaxAdjEcoTreeHeightMeters);
        ulong baseHash = HashCoordSeed(terrain.WorldSeed, coord.CellX, coord.CellZ);
        var placedLandmarks = new List<(Meter X, Meter Z, Meter RockRadius)>(maxLandmarks + 12);

        // Solved deposits have priority over incidental landmarks. Cell loading
        // cannot move a geological block to accommodate a later generation of trees.
        var page = terrain.LocalFluvialErosion.StageBCoverage.GetOrSolveL3Container(coord.CellX, coord.CellZ);
        AppendDepositFeatures(page,cell.Features,placedLandmarks);

        // Expose residual corestones where incision has removed the overburden.
        AppendStreamExhumedLagBoulders(terrain, coord, minX, minZ, size, maxAdjTrunkRadius, ecoTrees, cell.Features, placedLandmarks);

        var ledge = FindExposedLedge(page, terrain.Seed, minX, minZ);
        for (int i = ledge == null ? 0 : -1; i < attempts && placed < maxLandmarks; i++)
        {
            ulong h = ModelMath.SplitMix64(baseHash ^ ((ulong)(uint)i * 0x9E3779B97F4A7C15UL));
            Meter xm = i < 0 ? ledge!.XMeters : minX + landmarkMargin + landmarkSpan * HashUnit(h, 1UL);
            Meter zm = i < 0 ? ledge!.ZMeters : minZ + landmarkMargin + landmarkSpan * HashUnit(h, 2UL);
            string surf = terrain.SurfaceAt(xm, zm);
            if (i < 0 && surf == "road") continue;

            if (surf == "road")
            {
                if (HashUnit(h, 3UL) < Fraction.Of(0.16))
                {
                    bool roadCrowded = false;
                    for (int k = 0; k < placedLandmarks.Count; k++)
                    {
                        Fraction dx = (placedLandmarks[k].X - xm).Meters();
                        Fraction dz = (placedLandmarks[k].Z - zm).Meters();
                        if (dx * dx + dz * dz < minLandmarkDistSq) { roadCrowded = true; break; }
                    }
                    if (roadCrowded) continue;

                    cell.Features.Add(new WorldFeature
                    {
                        Id = $"{coord.CellX}_{coord.CellZ}_geo_{placed}",
                        Kind = FeatureKind.TrailCairn,
                        XMeters = xm,
                        ZMeters = zm,
                        ScaleFrac = Fraction.Of(0.85) + HashUnit(h, 4UL) * Fraction.Of(0.35),
                        HeightMeters = Meter.Create(0.9) + Meter.Create(0.4) * HashUnit(h, 5UL),
                        YawRadians = HashUnit(h, 6UL) * TwoPi,
                        Summary = "Stacked stone trail cairn along the old track.",
                    });
                    placedLandmarks.Add((xm, zm, Meter.Zero));
                    placed++;
                }
                continue;
            }

            WorldFeature? feature = i < 0 ? ledge : PickGeologicalLandmarkForSite(coord, placed, xm, zm, surf, h);
            if (feature is null) continue;

            Meter candRockRadius = RockFootprintRadiusMeters(feature);
            if (candRockRadius > Meter.Zero)
            {
                if (!terrain.IsClearOfFluvialChannel(xm, zm, candRockRadius))
                    continue;

                // Allow for neighboring trunks when selecting an attached shelter ledge.
                Meter edgeClear = candRockRadius + maxAdjTrunkRadius + Meter.Create(0.10);
                if (xm < minX + edgeClear || xm > minX + size - edgeClear
                    || zm < minZ + edgeClear || zm > minZ + size - edgeClear)
                    continue;

                // Check trunks in the same cell.
                bool hitsTree = false;
                for (int tIdx = 0; tIdx < ecoTrees.Length; tIdx++)
                {
                    ref readonly EcoTree t = ref ecoTrees[tIdx];
                    Meter trunkR = EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
                    Fraction minDist = (candRockRadius + trunkR).Meters();
                    Fraction dx = (t.XMeters - xm).Meters();
                    Fraction dz = (t.ZMeters - zm).Meters();
                    if (dx * dx + dz * dz < minDist * minDist)
                    {
                        hitsTree = true;
                        break;
                    }
                }
                if (hitsTree) continue;
            }

            bool crowded = false;
            for (int k = 0; k < placedLandmarks.Count; k++)
            {
                Fraction dx = (placedLandmarks[k].X - xm).Meters();
                Fraction dz = (placedLandmarks[k].Z - zm).Meters();
                Fraction minSpacing = Fraction.Of(3.0).Max((candRockRadius + placedLandmarks[k].RockRadius).Meters());
                if (dx * dx + dz * dz < minSpacing * minSpacing) { crowded = true; break; }
            }
            if (crowded) continue;

            cell.Features.Add(feature);
            placedLandmarks.Add((xm, zm, candRockRadius));
            placed++;
        }

        return cell;
    }

    internal static Meter SamplePreHoloceneSurfaceMeters(TerrainField terrain, Meter xMeters, Meter zMeters)
        => terrain.RawElevationAt(xMeters, zMeters);

    private static void AppendStreamExhumedLagBoulders(
        TerrainField terrain,
        CellCoord coord,
        Meter minX,
        Meter minZ,
        Meter size,
        Meter maxAdjTrunkRadius,
        ReadOnlySpan<EcoTree> ecoTrees,
        List<WorldFeature> destination,
        List<(Meter X, Meter Z, Meter RockRadius)> placedLandmarks)
    {
        Meter maxX = minX + size;
        Meter maxZ = minZ + size;
        var buriedBoulders = new List<GeologyBuriedBoulder>(64);
        terrain.Geology.CollectBuriedBouldersInBounds(
            minX, minZ, maxX, maxZ, buriedBoulders,
            (bx, bz) => SamplePreHoloceneSurfaceMeters(terrain, bx, bz));

        for (int i = 0; i < buriedBoulders.Count; i++)
        {
            GeologyBuriedBoulder b = buriedBoulders[i];
            if (b.XMeters < minX || b.XMeters >= maxX || b.ZMeters < minZ || b.ZMeters >= maxZ)
                continue;

            Meter carvedElev = terrain.ElevationAt(b.XMeters, b.ZMeters);
            if (!RockiesGeologyField.ShouldExhume(b, carvedElev))
                continue;

            b = b.SettleAtBed(carvedElev);
            Fraction scaleFrac = (b.RadiusMeters / Meter.Create(0.75)).LimitTo(Fraction.Of(0.10), Fraction.Of(2.85));
            Meter candRockRadius = b.RadiusMeters;

            if (HitsAnyEcoTree(b.XMeters, b.ZMeters, candRockRadius, ecoTrees))
                continue;

            Meter edgeClear = candRockRadius + maxAdjTrunkRadius + Meter.Create(0.10);
            if (b.XMeters < minX + edgeClear || b.XMeters > maxX - edgeClear
                || b.ZMeters < minZ + edgeClear || b.ZMeters > maxZ - edgeClear)
            {
                if (HitsAdjacentCellTrees(terrain, coord, b.XMeters, b.ZMeters, candRockRadius, minX, minZ, maxX, maxZ, edgeClear))
                    continue;
            }

            bool crowded = false;
            for (int k = 0; k < placedLandmarks.Count; k++)
            {
                Fraction dx = (placedLandmarks[k].X - b.XMeters).Meters();
                Fraction dz = (placedLandmarks[k].Z - b.ZMeters).Meters();
                Fraction minSpacing = (candRockRadius + placedLandmarks[k].RockRadius).Meters();
                if (dx * dx + dz * dz < minSpacing * minSpacing)
                {
                    crowded = true;
                    break;
                }
            }
            if (crowded)
                continue;

            Fraction shelterFrac = b.HeightMeters < Meter.Create(0.35)
                ? Fraction.Zero
                : ((b.HeightMeters - Meter.Create(0.35)) / Meter.Create(1.60)).Limit01() * Fraction.Of(0.55);

            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_lag_{b.Id:x}",
                Kind = FeatureKind.Boulder,
                IsExhumedLagBoulder = true,
                BurialMeters = Meter.Max(Meter.Zero, carvedElev - b.BaseElevMeters),
                XMeters = b.XMeters,
                ZMeters = b.ZMeters,
                ScaleFrac = scaleFrac,
                HeightMeters = b.HeightMeters,
                RadiusMeters = b.RadiusMeters,
                YawRadians = HashUnit((ulong)b.Id, 23UL) * TwoPi,
                WindShelterFrac = shelterFrac,
                Summary = b.RadiusMeters < Meter.Create(0.22)
                    ? "Residual cobble uncovered by stream carving."
                    : b.RadiusMeters < Meter.Create(0.45)
                        ? "Stream-washed fieldstone uncovered by valley erosion."
                        : "Residual boulder uncovered by stream carving.",
            });
            if (b.RadiusMeters >= Meter.Create(0.35))
                placedLandmarks.Add((b.XMeters, b.ZMeters, candRockRadius));
        }
    }

    private static bool HitsAnyEcoTree(
        Meter xm,
        Meter zm,
        Meter candRockRadius,
        ReadOnlySpan<EcoTree> ecoTrees)
    {
        for (int tIdx = 0; tIdx < ecoTrees.Length; tIdx++)
        {
            ref readonly EcoTree t = ref ecoTrees[tIdx];
            Meter trunkR = EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
            Fraction minDist = (candRockRadius + trunkR).Meters();
            Fraction dx = (t.XMeters - xm).Meters();
            Fraction dz = (t.ZMeters - zm).Meters();
            if (dx * dx + dz * dz < minDist * minDist)
                return true;
        }
        return false;
    }

    private static bool HitsAdjacentCellTrees(
        TerrainField terrain,
        CellCoord coord,
        Meter xm,
        Meter zm,
        Meter candRockRadius,
        Meter minX,
        Meter minZ,
        Meter maxX,
        Meter maxZ,
        Meter edgeClear)
    {
        int dx0 = xm < minX + edgeClear ? -1 : 0;
        int dx1 = xm > maxX - edgeClear ? 1 : 0;
        int dz0 = zm < minZ + edgeClear ? -1 : 0;
        int dz1 = zm > maxZ - edgeClear ? 1 : 0;
        for (int dz = dz0; dz <= dz1; dz++)
        {
            for (int dx = dx0; dx <= dx1; dx++)
            {
                if (dx == 0 && dz == 0)
                    continue;
                EcoCellFeaturesView adj = terrain.GetCellFeatures(coord.CellX + dx, coord.CellZ + dz);
                if (HitsAnyEcoTree(xm, zm, candRockRadius, adj.Trees.Span))
                    return true;
            }
        }
        return false;
    }

    private static void AppendEcoCellFeatures(
        TerrainField terrain,
        CellCoord coord,
        List<WorldFeature> destination,
        in EcoCellFeaturesView eco)
    {
        ReadOnlySpan<EcoTree> trees = eco.Trees.Span;
        // Project trees consistently at first load and on ecological refresh.
        // A block centered across a page edge can still intersect a trunk here.
        var blocks = new List<GeologyBuriedBoulder>();
        if (!trees.IsEmpty)
        {
            var stage = terrain.LocalFluvialErosion.StageBCoverage;
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
            {
                var page = stage.GetOrSolveL3Container(coord.CellX + dx, coord.CellZ + dz);
                foreach (var rock in page.Rocks) blocks.Add(rock.Block);
            }
        }
        for (int i = 0; i < trees.Length; i++)
        {
            ref readonly EcoTree t = ref trees[i];
            Meter trunk = EstimateTreeTrunkClearanceRadiusMeters(t.HeightMeters);
            bool intersects = false;
            foreach (var block in blocks)
            {
                Fraction dx = (t.XMeters - block.XMeters).Meters();
                Fraction dz = (t.ZMeters - block.ZMeters).Meters();
                Fraction separation = (trunk + block.RadiusMeters).Meters();
                if (dx*dx + dz*dz < separation*separation) { intersects = true; break; }
            }
            if (intersects) continue;

            bool isConifer = t.Guild is PlantGuild.SubalpineConifer or PlantGuild.MontanePine;
            Meter nominalCrown = t.HeightMeters * Fraction.Of(0.21);
            Fraction scale = nominalCrown > Meter.Create(0.05)
                ? (t.CrownRadiusMeters / nominalCrown).LimitTo(Fraction.Of(0.45), Fraction.Of(1.95))
                : Fraction.One;
            Fraction deadness = t.DeadnessFrac;
            Fraction live = (Fraction.One - deadness).Limit01();
            Fraction windShelter = isConifer
                ? (Fraction.Of(0.18) + live * Fraction.Of(0.28) * Fraction.Min(Fraction.Of(1.2), scale)).LimitTo(Fraction.Of(0.10), Fraction.Of(0.55))
                : (Fraction.Of(0.10) + live * Fraction.Of(0.16)).LimitTo(Fraction.Of(0.05), Fraction.Of(0.35));
            Fraction rainShelter = isConifer
                ? (live * Fraction.Of(0.34)).LimitTo(Fraction.Zero, Fraction.Of(0.45))
                : (live * Fraction.Of(0.18)).LimitTo(Fraction.Zero, Fraction.Of(0.25));
            MassKg dryFuel = MassKg.Kg((t.WoodyBiomassKg.Kg() * (Fraction.Of(0.12) + Fraction.Of(0.55) * deadness)).LimitTo(Fraction.Of(0.2), Fraction.Of(25.0)));
            MassKg dampFuel = MassKg.Kg((t.WoodyBiomassKg.Kg() * (Fraction.Of(0.45) - Fraction.Of(0.25) * deadness)).LimitTo(Fraction.Of(0.2), Fraction.Of(25.0)));

            string summary = t.IsLightningScarred && t.IsDead
                ? "Lightning-struck dead snag with charred, split bark."
                : t.IsLightningScarred
                    ? "Lightning-scarred tree with a charred vertical bark seam."
                    : t.IsDead
                        ? (isConifer ? "Standing dead conifer snag with brittle branches." : "Standing dead aspen trunk with pale peeling bark.")
                        : t.Guild switch
                        {
                            PlantGuild.SubalpineConifer => "Engelmann spruce / subalpine fir grown from cell history.",
                            PlantGuild.MontanePine => "Colorado montane pine rooted in upland regolith.",
                            _ => "Colorado quaking aspen stem with pale bark.",
                        };

            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_t_{t.StableId:x}",
                Kind = isConifer ? FeatureKind.ConiferTree : FeatureKind.DeciduousTree,
                EcoStableId = t.StableId,
                EcoGuild = t.Guild,
                XMeters = t.XMeters,
                ZMeters = t.ZMeters,
                ScaleFrac = scale,
                HeightMeters = t.HeightMeters,
                RadiusMeters = t.DbhMeters * Fraction.Of(0.5),
                CrownRadiusMeters = t.CrownRadiusMeters,
                YawRadians = t.YawRad.Radians(),
                LeanFrac = t.LeanFrac,
                DeadnessFrac = deadness,
                IsSnag = t.IsSnag,
                IsLightningScarred = t.IsLightningScarred,
                WindShelterFrac = windShelter,
                RainShelterFrac = rainShelter,
                DryFuelKg = dryFuel,
                DampFuelKg = dampFuel,
                Summary = summary,
            });
        }

        ReadOnlySpan<EcoShrubPatch> shrubs = eco.Shrubs.Span;
        for (int i = 0; i < shrubs.Length; i++)
        {
            ref readonly EcoShrubPatch s = ref shrubs[i];
            Fraction scale = (s.CrownRadiusMeters / Meter.Create(1.1)).LimitTo(Fraction.Of(0.5), Fraction.Of(2.0));
            bool isRiparian = s.Guild == PlantGuild.RiparianShrub;
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_s_{s.StableId:x}",
                Kind = FeatureKind.BrushPatch,
                EcoStableId = s.StableId,
                EcoGuild = s.Guild,
                XMeters = s.XMeters,
                ZMeters = s.ZMeters,
                ScaleFrac = scale,
                HeightMeters = s.HeightMeters,
                RadiusMeters = s.CrownRadiusMeters,
                YawRadians = HashUnit(s.StableId, 7UL) * TwoPi,
                DeadnessFrac = s.DeadnessFrac,
                DryFuelKg = isRiparian ? MassKg.Kg(Fraction.Of(0.4)) : MassKg.Kg(Fraction.Of(1.2)),
                DampFuelKg = isRiparian ? MassKg.Kg(Fraction.Of(2.2)) : MassKg.Kg(Fraction.Of(0.8)),
                Summary = isRiparian
                    ? "Riparian willow and alder thicket stabilizing the moist bank."
                    : "Dry upland sagebrush and currant shrub patch.",
            });
        }

        AppendDeadwoodFeatures(coord, destination, in eco);
    }

    internal static void AppendDeadwoodFeatures(CellCoord coord, List<WorldFeature> destination, in EcoCellFeaturesView eco)
    {
        ReadOnlySpan<EcoFallenLog> logs = eco.FallenLogs.Span;
        for (int i = 0; i < logs.Length; i++)
        {
            ref readonly EcoFallenLog lg = ref logs[i];
            Fraction scale = (lg.LengthMeters / Meter.Create(3.6)).LimitTo(Fraction.Of(0.6), Fraction.Of(2.2));
            Meter diam = Meter.Max(Meter.Create(0.20), lg.RadiusMeters * Fraction.Of(2.0));
            string summary = lg.Source switch
            {
                EcoFallenLogSource.PlayerFelled => "Felled timber trunk resting beside its fresh stump.",
                EcoFallenLogSource.LightningStrike => "Shattered lightning-felled timber trunk with charred splinters.",
                EcoFallenLogSource.SnagFall => "Toppled dead snag trunk with weathered, decaying heartwood.",
                _ => "Wind-thrown timber trunk with harvestable deadwood.",
            };
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_l_{lg.StableId:x}",
                Kind = FeatureKind.DeadfallLog,
                EcoStableId = lg.StableId,
                SourceTreeStableId = lg.SourceTreeStableId,
                EcoGuild = lg.Guild,
                XMeters = lg.XMeters,
                ZMeters = lg.ZMeters,
                ScaleFrac = scale,
                HeightMeters = diam,
                LengthMeters = lg.LengthMeters,
                RadiusMeters = lg.RadiusMeters,
                YawRadians = lg.FallYawRad.Radians(),
                DeadnessFrac = Fraction.One,
                DecayByte = lg.DecayByte,
                WoodMoistureFrac = lg.WoodMoistureFrac,
                FallCause = lg.Source,
                IsLightningScarred = lg.IsLightningScarred,
                WindShelterFrac = Fraction.Of(0.25),
                DryFuelKg = lg.DryFuelKg,
                DampFuelKg = lg.DampFuelKg,
                Summary = summary,
            });
        }

        ReadOnlySpan<EcoStump> stumps = eco.Stumps.Span;
        for (int i = 0; i < stumps.Length; i++)
        {
            ref readonly EcoStump st = ref stumps[i];
            Meter radius = st.DbhMeters * Fraction.Of(0.5);
            Fraction scale = (st.DbhMeters / Meter.Create(0.35)).LimitTo(Fraction.Of(0.5), Fraction.Of(2.2));
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_stump_{st.StableId:x}",
                Kind = FeatureKind.TreeStump,
                EcoStableId = st.StableId,
                SourceTreeStableId = st.SourceTreeStableId,
                EcoGuild = st.Guild,
                XMeters = st.XMeters,
                ZMeters = st.ZMeters,
                ScaleFrac = scale,
                HeightMeters = st.IsLightningSplit ? Meter.Create(1.15) : Meter.Create(0.55),
                RadiusMeters = radius,
                YawRadians = HashUnit(st.StableId, 19UL) * TwoPi,
                DeadnessFrac = Fraction.One,
                DecayByte = st.RootDecayByte,
                IsLightningScarred = st.IsLightningSplit,
                IsLightningSplit = st.IsLightningSplit,
                Summary = st.IsLightningSplit
                    ? "Jagged lightning-split tree stump with charred splinters."
                    : "Cut timber stump left from tree felling.",
            });
        }

        ReadOnlySpan<EcoStick> sticks = eco.Sticks.Span;
        for (int i = 0; i < sticks.Length; i++)
        {
            ref readonly EcoStick sk = ref sticks[i];
            Fraction scale = (sk.LengthMeters / Meter.Create(1.0)).LimitTo(Fraction.Of(0.4), Fraction.Of(1.8));
            Meter diam = Meter.Max(Meter.Create(0.03), sk.RadiusMeters * Fraction.Of(2.0));
            destination.Add(new WorldFeature
            {
                Id = $"{coord.CellX}_{coord.CellZ}_eco_stick_{sk.StableId:x}",
                Kind = FeatureKind.FallenStick,
                EcoStableId = sk.StableId,
                EcoGuild = sk.Guild,
                XMeters = sk.XMeters,
                ZMeters = sk.ZMeters,
                ScaleFrac = scale,
                HeightMeters = diam,
                LengthMeters = sk.LengthMeters,
                RadiusMeters = sk.RadiusMeters,
                YawRadians = sk.YawRad.Radians(),
                DeadnessFrac = Fraction.One,
                DecayByte = sk.DecayByte,
                WoodMoistureFrac = sk.WoodMoistureFrac,
                DryFuelKg = sk.DryFuelKg,
                DampFuelKg = sk.DampFuelKg,
                Summary = sk.WoodMoistureFrac <= Fraction.Of(0.22)
                    ? "Dry fallen branch stick suitable for kindling."
                    : "Damp fallen branch stick shed from the canopy.",
            });
        }
    }

    private static WorldFeature? FindExposedLedge(StageBL3Container page, int seed, Meter minX, Meter minZ)
    {
        const int side = StageBL3Container.SideL0;
        var bed = page.SurfaceElevLocalMeters;
        Meter dx = StageBPhysicsConstants.CellSizeMeters;
        Meter best = Meter.Create(2); // standing clearance [D]
        WorldFeature? ledge = null;
        for (int row = 1; row < side - 1; row++)
        for (int col = 1; col < side - 1; col++)
        {
            int j = row * side + col;
            Meter toe = Meter.Min(Meter.Min(bed[j-1], bed[j+1]), Meter.Min(bed[j-side], bed[j+side]));
            Meter face = bed[j] - page.RegolithDepthMeters[j] - toe;
            if (face <= best) continue;
            Meter x = minX + dx * Fraction.Of(col + 0.5);
            Meter z = minZ + dx * Fraction.Of(row + 0.5);
            var panel = JointBlock.At(seed, x, z, page.FractureWeakness[j]);
            if (panel.LengthMeters < dx || panel.WidthMeters < dx * Fraction.Of(0.5)) continue;
            best = face;
            Fraction cover = panel.WidthMeters / (panel.WidthMeters + face);
            ledge = new WorldFeature
            {
                Id = $"{page.L3X}_{page.L3Z}_ledge_{j}",
                Kind = FeatureKind.RockOverhang,
                XMeters = x, ZMeters = z, HeightMeters = face,
                ScaleFrac = panel.LengthMeters / dx,
                YawRadians = panel.StrikeRad.Radians(),
                WindShelterFrac = cover, RainShelterFrac = cover,
                Summary = "Jointed bedrock ledge above a free face.",
            };
        }
        return ledge;
    }

    private static WorldFeature? PickGeologicalLandmarkForSite(
        CellCoord coord, int index, Meter xm, Meter zm,
        string surf, ulong h)
    {
        string id = $"{coord.CellX}_{coord.CellZ}_geo_{index}";
        Fraction yaw = HashUnit(h, 11UL) * TwoPi;
        Fraction r = HashUnit(h, 12UL);

        if (surf == "snow") return null;

        if (surf == "rock" || surf == "gravel") return null;

        if (surf == "mud" || surf == "sand")
        {
            if (r >= Fraction.Of(0.35) && r < Fraction.Of(0.65))
            {
                return new WorldFeature
                {
                    Id = id,
                    Kind = FeatureKind.AnimalSign,
                    XMeters = xm,
                    ZMeters = zm,
                    ScaleFrac = Fraction.One,
                    HeightMeters = Meter.Create(0.2),
                    YawRadians = yaw,
                    Summary = "Hoofprints pressed into the soft bank heading along the draw.",
                };
            }
            return null;
        }

        if (r < Fraction.Of(0.55)) return null;
        if (r < Fraction.Of(0.75))
        {
            return new WorldFeature
            {
                Id = id,
                Kind = FeatureKind.AnimalSign,
                XMeters = xm,
                ZMeters = zm,
                ScaleFrac = Fraction.One,
                HeightMeters = Meter.Create(0.2),
                YawRadians = yaw,
                Summary = "Game trail scuffs and droppings through the woodland duff.",
            };
        }
        return null;
    }

    private static ulong HashCoordSeed(ulong worldSeed, int cellX, int cellZ)
    {
        unchecked
        {
            ulong h = worldSeed * 0x9E3779B97F4A7C15UL;
            h ^= (ulong)(uint)cellX * 0xBF58476D1CE4E5B9UL;
            h ^= (ulong)(uint)cellZ * 0x94D049BB133111EBUL;
            return ModelMath.SplitMix64(h);
        }
    }

    private static Fraction HashUnit(ulong h, ulong salt)
    {
        ulong m = ModelMath.SplitMix64(h ^ (salt * 0x9E3779B97F4A7C15UL));
        return Fraction.Of(m >> 11) * HashInvScale;
    }
}
