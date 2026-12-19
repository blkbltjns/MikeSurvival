using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Read-only watershed projections for rendering and explicit physical edits.</summary>
public sealed class DynamicWaterField
{
    public const int BlockCells = 64;
    public const int VisualCellsSide = BlockCells / 2 + 2;
    public static readonly Meter CellSizeMeters = Meter.Create(0.25);
    public static readonly Meter BlockSpanMeters = CellSizeMeters * Fraction.Of(BlockCells);
    public static readonly Meter MaxJumpEmitterRadiusMeters = Meter.Create(26.0);
    private const int Side = BlockCells + 3;
    private const int MaxGeologicalCacheCells = 1024;
    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly Fraction AreaShare = (CellSizeMeters / WorldGrid.L0Meters) * (CellSizeMeters / WorldGrid.L0Meters);
    private static readonly Meter NeighborBoulderEdgeMarginMeters = Meter.Create(4.0);
    private static readonly Meter MinCrossSectionDepthMeters = Meter.Create(0.005);

    private readonly TerrainField _terrain;
    private readonly RockiesGeologyField _geology;
    // Lock ordering: _mutationLock (outer, may call _terrain) -> _edits (strict leaf lock, in-memory only).
    private readonly object _mutationLock = new();
    private readonly object _edits = new();
    private readonly object _view = new();
    private readonly Dictionary<(int X, int Z), Meter> _groundMeters = new();
    private readonly ConcurrentDictionary<(int X, int Z), int> _revisions = new();
    private readonly HashSet<CellCoord> _dirty = new();
    private readonly List<DynamicWaterLogObstacle> _logs = new();
    private readonly List<DynamicWaterBoulderObstacle> _boulders = new();
    private readonly ConcurrentDictionary<CellCoord, Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>> _buriedBoulders = new();
    private readonly object _buriedBouldersLock = new();
    private readonly Queue<CellCoord> _buriedBouldersOrder = new();
    private readonly ConcurrentDictionary<CellCoord, Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>> _geological = new();
    private readonly object _geologicalLock = new();
    private readonly Queue<CellCoord> _geologicalOrder = new();
    private FocusState _focus = FocusState.Empty;
    private volatile DynamicWaterBoulderObstacle[] _playerBoulders = Array.Empty<DynamicWaterBoulderObstacle>();
    private int _bedRevision, _playerObstacleRevision, _visualObstacleRevision, _nextId, _hasBedEdits, _nextProjectionVersion;
    private long _viewEpoch;

    internal DynamicWaterField(TerrainField terrain, RockiesGeologyField geology)
    {
        _terrain = terrain;
        _geology = geology;
    }

    private FocusState CurrentFocus => Volatile.Read(ref _focus);
    private Dictionary<(int X, int Z), Projection> View => CurrentFocus.ByKey;
    public bool HasActiveBlocks => View.Count != 0;
    public bool HasBedEdits => Volatile.Read(ref _hasBedEdits) != 0;
    public int BedRevision => Volatile.Read(ref _bedRevision);
    /// <summary>Revision incremented only when flow-displacing player obstacles change.</summary>
    public int ObstacleRevision => Volatile.Read(ref _playerObstacleRevision);
    /// <summary>Revision incremented when visual-only fallen-log spray tags change.</summary>
    public int VisualObstacleRevision => Volatile.Read(ref _visualObstacleRevision);
    public int SurfaceStateRevision => unchecked(_terrain.Unified2mHydrologyRevision + BedRevision + ObstacleRevision);
    public IReadOnlyList<DynamicWaterLogObstacle> Logs { get { lock (_edits) return _logs.ToArray(); } }
    public IReadOnlyList<DynamicWaterBoulderObstacle> Boulders { get { lock (_edits) return _boulders.ToArray(); } }

    private void RebuildPlayerBouldersLocked()
        => _playerBoulders = _boulders.ToArray();

    public DynamicWaterObstacleSnapshot SnapshotPlayerObstacles()
    {
        lock (_edits)
        {
            return new DynamicWaterObstacleSnapshot(
                _logs.FindAll(static l => !l.IsVisualOnly).ToArray(),
                _boulders.ToArray(),
                ObstacleRevision);
        }
    }

    private static int Block(Meter xMeters) => (xMeters / BlockSpanMeters).FloorToInt();
    private static Meter Origin(int b) => BlockSpanMeters * Fraction.Of(b);
    private static int Index(Meter xMeters) => (xMeters / CellSizeMeters).FloorToInt();
    private static Meter Center(int i) => CellSizeMeters * (Fraction.Of(i) + Half);
    private static Meter ParentCenter(int i) => WorldGrid.CoordCenterMeters(WorldGridLevel.L0, i);
    private static Fraction Square(Fraction value) => value * value;
    private static Meter Distance(Meter dx, Meter dz) => Meter.Hypot(dx, dz);

    public int GetMaxBedRevisionInBounds(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        int maximum = 0;
        for (int z = Block(Meter.Min(minZMeters, maxZMeters)); z <= Block(Meter.Max(minZMeters, maxZMeters)); z++)
        for (int x = Block(Meter.Min(minXMeters, maxXMeters)); x <= Block(Meter.Max(minXMeters, maxXMeters)); x++)
            if (_revisions.TryGetValue((x, z), out int revision)) maximum = Math.Max(maximum, revision);
        return maximum;
    }

    public Meter SampleBedDeltaMeters(Meter xMeters, Meter zMeters)
    {
        if (!HasBedEdits) return Meter.Zero;
        lock (_edits)
            return _groundMeters.TryGetValue((Index(xMeters), Index(zMeters)), out var delta) ? delta : Meter.Zero;
    }

    public void GetAndClearDirtyBedCells(List<CellCoord> destination)
    {
        lock (_edits)
        {
            destination.Clear();
            destination.AddRange(_dirty);
            _dirty.Clear();
        }
    }

    // Quadrature samples share the terrain editing grid. Integrate over the
    // entire parent area, including zero contribution outside the footprint.
    private static Dictionary<(int X, int Z), Meter> Integrate(
        Meter left, Meter top, Meter right, Meter bottom,
        Func<Meter, Meter, Meter> height)
    {
        var result = new Dictionary<(int, int), Meter>();
        for (int z = Index(top); z <= Index(bottom); z++)
        for (int x = Index(left); x <= Index(right); x++)
        {
            Meter wx = Center(x), wz = Center(z);
            Meter h = height(wx, wz);
            if (h.Meters() == Fraction.Zero) continue;
            var key = (WorldGrid.WorldToCoord(WorldGridLevel.L0, wx), WorldGrid.WorldToCoord(WorldGridLevel.L0, wz));
            result.TryGetValue(key, out Meter sum);
            result[key] = sum + h * AreaShare;
        }
        return result;
    }

    private void Apply(Dictionary<(int X, int Z), Meter> changes, WaterInputKind kind, Fraction sign)
    {
        if (changes.Count == 0) return;
        var inputs = new WaterColumnInput[changes.Count];
        int i = 0;
        foreach (var change in changes)
        {
            Meter wx = ParentCenter(change.Key.X);
            Meter wz = ParentCenter(change.Key.Z);
            Meter delta = change.Value * sign;
            inputs[i++] = kind switch
            {
                WaterInputKind.Earth => WaterColumnInput.EarthDelta(wx, wz, delta),
                WaterInputKind.Obstacle => WaterColumnInput.ObstacleDelta(wx, wz, delta),
                WaterInputKind.Liquid => WaterColumnInput.LiquidDelta(wx, wz, delta),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            };
        }
        _terrain.ApplyWaterInputs(inputs);
    }

    public void ModifyBed(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter deltaMeters)
    {
        if (radiusMeters <= Meter.Zero || deltaMeters == Meter.Zero) return;
        lock (_mutationLock)
        {
            var points = new List<(Meter XMeters, Meter ZMeters, Meter DeltaMeters)>();
            Meter Edit(Meter x, Meter z)
            {
                Meter r = Distance(x - centerXMeters, z - centerZMeters);
                if (r >= radiusMeters) return Meter.Zero;
                Fraction u = Fraction.One - r / radiusMeters;
                Meter delta = deltaMeters * (u * u * (Fraction.Of(3) - Fraction.Of(2) * u));
                if (delta < Meter.Zero)
                    delta = Meter.Max(delta, -_terrain.ValleyDatumAslMeters - _terrain.ElevationAt(x, z));
                if (delta == Meter.Zero) return Meter.Zero;
                points.Add((x, z, delta));
                return delta;
            }

            var changes = Integrate(
                centerXMeters - radiusMeters, centerZMeters - radiusMeters,
                centerXMeters + radiusMeters, centerZMeters + radiusMeters, Edit);
            if (points.Count == 0) return;

            Apply(changes, WaterInputKind.Earth, Fraction.One);

            lock (_edits)
            {
                int revision = Interlocked.Increment(ref _bedRevision);
                foreach (var (x, z, delta) in points)
                {
                    var cellKey = (Index(x), Index(z));
                    _groundMeters[cellKey] = _groundMeters.TryGetValue(cellKey, out var prev) ? prev + delta : delta;
                    _revisions[(Block(x), Block(z))] = revision;
                    _dirty.Add(CellCoord.FromWorld(x, z));
                }
                Interlocked.Exchange(ref _hasBedEdits, 1);
            }
        }
    }

    public void AddWaterVolume(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter depthMeters)
    {
        if (radiusMeters <= Meter.Zero || depthMeters.Meters() == Fraction.Zero) return;
        var changes = Integrate(
            centerXMeters - radiusMeters, centerZMeters - radiusMeters,
            centerXMeters + radiusMeters, centerZMeters + radiusMeters,
            (x, z) => Distance(x - centerXMeters, z - centerZMeters) <= radiusMeters ? depthMeters : Meter.Zero);
        Apply(changes, WaterInputKind.Liquid, Fraction.One);
    }

    private static bool TryDistanceToLogBody(
        in DynamicWaterLogObstacle log, Meter x, Meter z, bool includeEnds, out Meter distanceMeters)
    {
        Meter dx = log.EndXMeters - log.StartXMeters, dz = log.EndZMeters - log.StartZMeters;
        Fraction ux = dx / CellSizeMeters, uz = dz / CellSizeMeters;
        Fraction length2 = ux * ux + uz * uz;
        Fraction t = length2 > Fraction.Zero
            ? (((x - log.StartXMeters) / CellSizeMeters) * ux + ((z - log.StartZMeters) / CellSizeMeters) * uz) / length2
            : Fraction.Zero;
        if (!includeEnds && (t < Fraction.Zero || t > Fraction.One))
        {
            distanceMeters = Meter.Zero;
            return false;
        }
        Fraction clampedT = t.Limit01();
        distanceMeters = Distance(x - log.StartXMeters - dx * clampedT, z - log.StartZMeters - dz * clampedT);
        return true;
    }

    private static Meter Profile(Meter r, Meter radius, Meter height)
        => r >= radius ? Meter.Zero : height * (Fraction.One - Square(r / radius)).Sqrt();

    private static Dictionary<(int X, int Z), Meter> IntegrateObstacleFootprint(in DynamicWaterLogObstacle log)
    {
        DynamicWaterLogObstacle localLog = log;
        Meter r = localLog.RadiusMeters;
        Fraction solidFrac = Fraction.One - localLog.UnderGapFrac;
        return Integrate(
            Meter.Min(localLog.StartXMeters, localLog.EndXMeters) - r,
            Meter.Min(localLog.StartZMeters, localLog.EndZMeters) - r,
            Meter.Max(localLog.StartXMeters, localLog.EndXMeters) + r,
            Meter.Max(localLog.StartZMeters, localLog.EndZMeters) + r,
            (x, z) => TryDistanceToLogBody(in localLog, x, z, includeEnds: false, out Meter dist)
                ? Profile(dist, r, r + r) * solidFrac
                : Meter.Zero);
    }

    private static Dictionary<(int X, int Z), Meter> IntegrateObstacleFootprint(in DynamicWaterBoulderObstacle rock)
    {
        Meter x = rock.CenterXMeters, z = rock.CenterZMeters, r = rock.RadiusMeters, h = rock.HeightMeters;
        return Integrate(
            x - r, z - r, x + r, z + r,
            (wx, wz) => Profile(Distance(wx - x, wz - z), r, h));
    }

    public DynamicWaterLogObstacle AddPlayerLog(
        Meter startXMeters, Meter startZMeters, Meter endXMeters, Meter endZMeters,
        Meter radiusMeters, Fraction underGapFrac)
    {
        if (radiusMeters <= Meter.Zero) throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (startXMeters == endXMeters && startZMeters == endZMeters)
            throw new ArgumentException("A log needs distinct endpoints.");

        lock (_mutationLock)
        {
            Meter baseMeters = _terrain.ElevationAt((startXMeters + endXMeters) * Half, (startZMeters + endZMeters) * Half);
            var candidate = new DynamicWaterLogObstacle(
                0, 0,
                startXMeters, startZMeters, endXMeters, endZMeters,
                radiusMeters, underGapFrac.Limit01(), baseMeters + radiusMeters);
            var footprint = IntegrateObstacleFootprint(in candidate);
            Apply(footprint, WaterInputKind.Obstacle, Fraction.One);

            lock (_edits)
            {
                int id = ++_nextId;
                var log = new DynamicWaterLogObstacle(
                    id, 0,
                    startXMeters, startZMeters, endXMeters, endZMeters,
                    radiusMeters, candidate.UnderGapFrac, candidate.CenterYMeters);
                _logs.Add(log);
                Interlocked.Increment(ref _playerObstacleRevision);
                return log;
            }
        }
    }

    public DynamicWaterLogObstacle AddVisualLogTag(
        int cellTag, Meter startXMeters, Meter startZMeters, Meter endXMeters, Meter endZMeters,
        Meter radiusMeters, Fraction underGapFrac)
    {
        if (cellTag == 0) throw new ArgumentOutOfRangeException(nameof(cellTag), "Visual log tags require a non-zero cell tag.");
        if (radiusMeters <= Meter.Zero) throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (startXMeters == endXMeters && startZMeters == endZMeters)
            throw new ArgumentException("A log needs distinct endpoints.");

        lock (_mutationLock)
        {
            Meter baseMeters = _terrain.ElevationAt((startXMeters + endXMeters) * Half, (startZMeters + endZMeters) * Half);
            lock (_edits)
            {
                int id = ++_nextId;
                var log = new DynamicWaterLogObstacle(
                    id, cellTag,
                    startXMeters, startZMeters, endXMeters, endZMeters,
                    radiusMeters, underGapFrac.Limit01(), baseMeters + radiusMeters);
                _logs.Add(log);
                Interlocked.Increment(ref _visualObstacleRevision);
                return log;
            }
        }
    }

    public DynamicWaterBoulderObstacle AddBoulder(Meter centerXMeters, Meter centerZMeters)
        => AddBoulder(centerXMeters, centerZMeters, Meter.Create(0.95), Meter.Create(0.55));

    public DynamicWaterBoulderObstacle AddBoulder(
        Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter heightMeters)
    {
        if (radiusMeters <= Meter.Zero || heightMeters <= Meter.Zero) throw new ArgumentOutOfRangeException();

        lock (_mutationLock)
        {
            Meter baseMeters = _terrain.ElevationAt(centerXMeters, centerZMeters);
            var candidate = new DynamicWaterBoulderObstacle(
                0, 0, centerXMeters, centerZMeters, radiusMeters, heightMeters, baseMeters);
            var footprint = IntegrateObstacleFootprint(in candidate);
            Apply(footprint, WaterInputKind.Obstacle, Fraction.One);

            lock (_edits)
            {
                int id = ++_nextId;
                var rock = new DynamicWaterBoulderObstacle(
                    id, 0, centerXMeters, centerZMeters, radiusMeters, heightMeters, baseMeters);
                _boulders.Add(rock);
                RebuildPlayerBouldersLocked();
                Interlocked.Increment(ref _playerObstacleRevision);
                return rock;
            }
        }
    }

    public int RemoveObstaclesByTag(int sourceTag)
    {
        if (sourceTag == 0) return 0;
        lock (_mutationLock)
        {
            lock (_edits)
            {
                int removedLogs = _logs.RemoveAll(l => l.SourceTag == sourceTag);
                if (removedLogs > 0) Interlocked.Increment(ref _visualObstacleRevision);
                return removedLogs;
            }
        }
    }

    public bool RemoveNearestPlayerObstacle(Meter xMeters, Meter zMeters)
        => RemoveNearestPlayerObstacle(xMeters, zMeters, Meter.Create(2.5));

    public bool RemoveNearestPlayerObstacle(Meter xMeters, Meter zMeters, Meter maxRadiusMeters)
    {
        // A nearby obstacle can belong to the watershed on the other side
        // of a divide. Only withdraw displacement when every occupied L0 column
        // belongs to a currently published owner.
        bool Available(Meter x, Meter z) => _terrain.Unified2mHydrology == null ||
            _terrain.TrySampleUnified2mSurfaceWater(x, z, out _, out _, out _, out _);

        bool FootprintAvailable(Dictionary<(int X, int Z), Meter> footprint, Meter fallbackX, Meter fallbackZ)
        {
            if (footprint.Count == 0)
                return Available(fallbackX, fallbackZ);
            foreach (var cell in footprint.Keys)
            {
                if (!Available(ParentCenter(cell.X), ParentCenter(cell.Z)))
                    return false;
            }
            return true;
        }

        lock (_mutationLock)
        {
            DynamicWaterLogObstacle[] logSnapshot;
            DynamicWaterBoulderObstacle[] boulderSnapshot;
            lock (_edits)
            {
                logSnapshot = _logs.ToArray();
                boulderSnapshot = _boulders.ToArray();
            }

            int bestLogId = -1;
            int bestBoulderId = -1;
            Dictionary<(int X, int Z), Meter>? bestFootprint = null;
            Meter bestDistance = maxRadiusMeters;

            for (int i = 0; i < logSnapshot.Length; i++)
            {
                var l = logSnapshot[i];
                if (l.IsVisualOnly) continue;
                if (!TryDistanceToLogBody(in l, xMeters, zMeters, includeEnds: true, out Meter d) || d > bestDistance)
                    continue;
                var footprint = IntegrateObstacleFootprint(in l);
                Meter midX = (l.StartXMeters + l.EndXMeters) * Half;
                Meter midZ = (l.StartZMeters + l.EndZMeters) * Half;
                if (!FootprintAvailable(footprint, midX, midZ))
                    continue;
                bestLogId = l.Id;
                bestBoulderId = -1;
                bestFootprint = footprint;
                bestDistance = d;
            }

            for (int i = 0; i < boulderSnapshot.Length; i++)
            {
                var b = boulderSnapshot[i];
                Meter d = Distance(xMeters - b.CenterXMeters, zMeters - b.CenterZMeters);
                if (d > bestDistance) continue;
                var footprint = IntegrateObstacleFootprint(in b);
                if (!FootprintAvailable(footprint, b.CenterXMeters, b.CenterZMeters))
                    continue;
                bestBoulderId = b.Id;
                bestLogId = -1;
                bestFootprint = footprint;
                bestDistance = d;
            }

            if (bestFootprint is null)
                return false;

            Apply(bestFootprint, WaterInputKind.Obstacle, -Fraction.One);

            lock (_edits)
            {
                if (bestBoulderId >= 0)
                {
                    int idx = _boulders.FindIndex(b => b.Id == bestBoulderId);
                    if (idx < 0) return false;
                    _boulders.RemoveAt(idx);
                    RebuildPlayerBouldersLocked();
                }
                else
                {
                    int idx = _logs.FindIndex(l => l.Id == bestLogId);
                    if (idx < 0) return false;
                    _logs.RemoveAt(idx);
                }
                Interlocked.Increment(ref _playerObstacleRevision);
            }
            return true;
        }
    }

    private static Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> IndexBoulders(
        List<GeologyBuriedBoulder> boulders)
    {
        // Index candidate footprints, including the footprint of a released
        // core. Exposure and settling are measured against the current bed.
        var index = new Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>();
        foreach (var rock in boulders)
        {
            Meter radius = Meter.Max(rock.RadiusMeters, rock.SettleAtBed(rock.BaseElevMeters).RadiusMeters);
            int lastX = WorldGrid.WorldToCoord(WorldGridLevel.L0, rock.XMeters + radius);
            int lastZ = WorldGrid.WorldToCoord(WorldGridLevel.L0, rock.ZMeters + radius);
            for (int iz = WorldGrid.WorldToCoord(WorldGridLevel.L0, rock.ZMeters - radius); iz <= lastZ; iz++)
            for (int ix = WorldGrid.WorldToCoord(WorldGridLevel.L0, rock.XMeters - radius); ix <= lastX; ix++)
            {
                if (!index.TryGetValue((ix, iz), out var bucket)) index[(ix, iz)] = bucket = new();
                bucket.Add(rock);
            }
        }
        return index;
    }

    private Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> BuildBuriedBoulderCell(CellCoord cell)
    {
        var result = new List<GeologyBuriedBoulder>();
        _geology.CollectBuriedBouldersInL3Cell(cell.CellX, cell.CellZ, result, _terrain.RawElevationAt);
        return IndexBoulders(result);
    }

    private Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> Catalogue(CellCoord cell)
    {
        var rocks = _terrain.StageBCoverage.GetOrSolveL3Container(cell.CellX, cell.CellZ).Rocks;
        var result = new List<GeologyBuriedBoulder>(rocks.Count);
        foreach (var deposit in rocks)
            result.Add(deposit.Block);
        return IndexBoulders(result);
    }

    public WaterSample SampleNaturalPointWater(Meter xMeters, Meter zMeters, ILiveWaterView? view = null)
    {
        _terrain.SampleWatershedCell(xMeters, zMeters, out Meter bedMeters, out var water, view: view);
        return ResolveNaturalPointWater(xMeters, zMeters, bedMeters, in water);
    }

    public bool SampleWettedCrossSection(
        Meter xMeters,
        Meter zMeters,
        out WettedCrossSectionSample section,
        ILiveWaterView? view = null)
    {
        WaterSample station = SampleNaturalPointWater(xMeters, zMeters, view);
        Fraction uRaw = station.FlowDirX;
        Fraction vRaw = station.FlowDirZ;
        Fraction length = (uRaw * uRaw + vRaw * vRaw).Sqrt();
        if (!station.IsSubmerged || station.WaterDepthMeters <= MinCrossSectionDepthMeters || length < Fraction.Of(1e-6))
        {
            section = WettedCrossSectionSample.Unavailable;
            return false;
        }

        Fraction u = uRaw / length;
        Fraction v = vRaw / length;
        Meter width = Meter.Zero;
        AreaM2 area = AreaM2.Zero;
        Meter peak = Meter.Zero;
        Fraction signedFluxM3PerSec = Fraction.Zero;
        bool truncated = false;

        for (int side = -1; side <= 1; side += 2)
        {
            for (int k = side < 0 ? 0 : 1; k <= 60; k++)
            {
                Meter offset = CellSizeMeters * Fraction.Of(side * k);
                WaterSample sample = k == 0
                    ? station
                    : SampleNaturalPointWater(
                        xMeters - offset * v,
                        zMeters + offset * u,
                        view);
                if (sample.WaterDepthMeters <= MinCrossSectionDepthMeters)
                    break;
                truncated |= k == 60;
                AreaM2 stripArea = sample.WaterDepthMeters * CellSizeMeters;
                width += CellSizeMeters;
                area += stripArea;
                peak = Meter.Max(peak, sample.WaterDepthMeters);
                signedFluxM3PerSec += stripArea.SquareMeters() * sample.CurrentSpeedMps.Mps()
                    * (u * sample.FlowDirX + v * sample.FlowDirZ);
            }
        }

        if (area <= AreaM2.Zero || width <= Meter.Zero)
        {
            section = WettedCrossSectionSample.Unavailable;
            return false;
        }

        DischargeM3PerSec clampedFlux = DischargeM3PerSec.M3PerSec(Fraction.Max(Fraction.Zero, signedFluxM3PerSec));
        section = new WettedCrossSectionSample(
            available: true,
            truncated: truncated,
            widthMeters: width,
            areaM2: area,
            meanDepthMeters: area / width,
            peakDepthMeters: peak,
            meanSpeedMps: clampedFlux / area,
            fluxM3PerSec: clampedFlux,
            flowDirXFrac: u,
            flowDirZFrac: v);
        return true;
    }

    private static Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> GetOrAddBoundedBoulderCell(
        ConcurrentDictionary<CellCoord, Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>> cache,
        object cacheLock,
        Queue<CellCoord> order,
        CellCoord key,
        Func<CellCoord, Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>> build)
    {
        if (cache.TryGetValue(key, out var page))
            return page;

        var built = build(key);
        lock (cacheLock)
        {
            if (!cache.TryGetValue(key, out page))
            {
                while (order.Count >= MaxGeologicalCacheCells)
                {
                    CellCoord oldest = order.Dequeue();
                    cache.TryRemove(oldest, out _);
                }
                cache[key] = built;
                order.Enqueue(key);
                page = built;
            }
            return page;
        }
    }

    private Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> GetOrAddBuriedBoulderCell(CellCoord key)
        => GetOrAddBoundedBoulderCell(_buriedBoulders, _buriedBouldersLock, _buriedBouldersOrder, key, BuildBuriedBoulderCell);

    private Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> GetOrAddGeologicalCell(CellCoord key)
        => GetOrAddBoundedBoulderCell(_geological, _geologicalLock, _geologicalOrder, key, Catalogue);

    private void ApplyBoulderLift(
        GeologyBuriedBoulder core,
        Meter xMeters,
        Meter zMeters,
        ref Meter lift)
    {
        Meter dx = (xMeters - core.XMeters).Abs(), dz = (zMeters - core.ZMeters).Abs();
        var released = core.SettleAtBed(core.BaseElevMeters);
        if (dx >= released.RadiusMeters || dz >= released.RadiusMeters) return;
        Meter anchor = _terrain.ElevationAt(core.XMeters, core.ZMeters);
        var rock = core.SettleAtBed(anchor);
        Meter height = rock.ExposedHeightAtBed(anchor);
        lift = Meter.Max(lift, Profile(Distance(dx, dz), rock.RadiusMeters, height));
    }

    internal WaterSample ResolveNaturalPointWater(Meter xMeters, Meter zMeters, Meter bedMeters, in WaterSample water)
    {
        if (!water.IsSubmerged) return water;
        Meter lift = Meter.Zero;
        var key = CellCoord.FromWorld(xMeters, zMeters);
        var tile = (WorldGrid.WorldToCoord(WorldGridLevel.L0, xMeters), WorldGrid.WorldToCoord(WorldGridLevel.L0, zMeters));
        Meter cellMinX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, key.CellX);
        Meter cellMinZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, key.CellZ);
        Meter cellMaxX = cellMinX + WorldGrid.L3Meters;
        Meter cellMaxZ = cellMinZ + WorldGrid.L3Meters;
        int dx0 = xMeters < cellMinX + NeighborBoulderEdgeMarginMeters ? -1 : 0;
        int dx1 = xMeters >= cellMaxX - NeighborBoulderEdgeMarginMeters ? 1 : 0;
        int dz0 = zMeters < cellMinZ + NeighborBoulderEdgeMarginMeters ? -1 : 0;
        int dz1 = zMeters >= cellMaxZ - NeighborBoulderEdgeMarginMeters ? 1 : 0;
        for (int dz = dz0; dz <= dz1; dz++)
        {
            for (int dx = dx0; dx <= dx1; dx++)
            {
                var cellKey = new CellCoord(key.CellX + dx, key.CellZ + dz);
                var buriedPage = GetOrAddBuriedBoulderCell(cellKey);
                if (buriedPage.TryGetValue(tile, out var buriedCores))
                {
                    foreach (var core in buriedCores)
                        ApplyBoulderLift(core, xMeters, zMeters, ref lift);
                }

                var page = GetOrAddGeologicalCell(cellKey);
                if (page.TryGetValue(tile, out var cores))
                {
                    foreach (var core in cores)
                        ApplyBoulderLift(core, xMeters, zMeters, ref lift);
                }
            }
        }

        var boulders = _playerBoulders;
        foreach (var b in boulders)
            lift = Meter.Max(lift, Profile(Distance(xMeters - b.CenterXMeters, zMeters - b.CenterZMeters),
                b.RadiusMeters, b.HeightMeters));
        Meter floor = bedMeters + lift;
        Meter depth = water.WaterSurfaceMeters - floor;
        // Dry protruding boulder tops return dry substrate so Surface classification does not mark exposed rock as saturated streambed.
        if (depth.Meters() <= Fraction.Zero) return WaterSample.Dry(floor, water.BedCarveMeters);
        return new WaterSample(water.WaterSurfaceMeters, depth, water.ChannelWidthMeters, water.BedCarveMeters,
            water.CurrentSpeedMps, water.DischargeM3PerSec, water.FlowDirX, water.FlowDirZ, water.WetnessFrac,
            water.SlopeFrac, FroudeNumber.From(water.CurrentSpeedMps, depth));
    }

    public bool TrySampleWater(Meter xMeters, Meter zMeters, out WaterSample sample)
    {
        sample = SampleNaturalPointWater(xMeters, zMeters);
        return sample.IsSubmerged;
    }

    public Meter SampleIceThicknessMeters(Meter xMeters, Meter zMeters) => _terrain.SampleSurfaceIceMeters(xMeters, zMeters);

    private sealed class Projection
    {
        public int ProjectionVersion, SourceRevision, SurfaceRevision, Wet;
        public bool IsLiveView, HasWater;
        public WaterVisualCell[]? Controls;
        public readonly DynamicWaterSample[] Grid = new DynamicWaterSample[Side * Side];
        public readonly Meter[] IceMeters = new Meter[Side * Side];
        public readonly List<DynamicWaterTurbulenceEmitter> Spray = new();
    }

    private sealed class FocusState
    {
        public static readonly FocusState Empty = new(
            new Dictionary<(int X, int Z), Projection>(),
            Array.Empty<((int X, int Z) Key, Projection Block)>());

        public readonly Dictionary<(int X, int Z), Projection> ByKey;
        public readonly ((int X, int Z) Key, Projection Block)[] Ordered;

        public FocusState(
            Dictionary<(int X, int Z), Projection> byKey,
            ((int X, int Z) Key, Projection Block)[] ordered)
        {
            ByKey = byKey;
            Ordered = ordered;
        }

        public static FocusState FromDictionary(Dictionary<(int X, int Z), Projection> map)
        {
            if (map.Count == 0) return Empty;
            var ordered = new ((int X, int Z) Key, Projection Block)[map.Count];
            int idx = 0;
            foreach (var pair in map)
                ordered[idx++] = (pair.Key, pair.Value);
            Array.Sort(ordered, static (a, b) =>
            {
                int cmp = a.Key.Z.CompareTo(b.Key.Z);
                return cmp != 0 ? cmp : a.Key.X.CompareTo(b.Key.X);
            });
            return new FocusState(map, ordered);
        }
    }

    private bool ReadPoint(Meter x, Meter z, out DynamicWaterSample sample, ILiveWaterView? view = null)
    {
        bool found = _terrain.SampleWatershedCell(x, z, out var bed, out var water, measureSection: false, view: view);
        var point = ResolveNaturalPointWater(x, z, bed, in water);
        Meter floor = point.WaterSurfaceMeters - point.WaterDepthMeters;
        sample = new DynamicWaterSample(floor, point.WaterDepthMeters, point.CurrentSpeedMps * point.FlowDirX,
            point.CurrentSpeedMps * point.FlowDirZ, point.CurrentSpeedMps, point.FroudeNumber, Fraction.Zero,
            Meter.Max(Meter.Zero, floor - bed));
        return found;
    }

    public bool TrySampleDynamic(Meter xMeters, Meter zMeters, out DynamicWaterSample sample)
        => ReadPoint(xMeters, zMeters, out sample) && sample.IsWet;

    private bool Wet(Meter x, Meter z, ILiveWaterView source)
    {
        int steps = (BlockSpanMeters / WorldGrid.L0Meters).FloorToInt();
        for (int j = 0; j <= steps; j++)
        for (int i = 0; i <= steps; i++)
        {
            Meter sx = x + WorldGrid.L0Meters * Fraction.Of(i), sz = z + WorldGrid.L0Meters * Fraction.Of(j);
            if (source.HasSurfaceWater(sx, sz))
                return true;
        }
        return false;
    }

    private Projection? Build(
        int bx, int bz, int sourceRevision, int surfaceRevision,
        bool isLiveView, ILiveWaterView source, WaterControlReader? controls)
    {
        var block = new Projection
        {
            ProjectionVersion = Interlocked.Increment(ref _nextProjectionVersion),
            SourceRevision = sourceRevision,
            SurfaceRevision = surfaceRevision,
            IsLiveView = isLiveView
        };
        const int stride = Side + 4;
        var points = new DynamicWaterSample[stride * stride];
        Meter X(int i) => Origin(bx) + CellSizeMeters * Fraction.Of(i - 1);
        Meter Z(int j) => Origin(bz) + CellSizeMeters * Fraction.Of(j - 1);
        for (int j = -2; j <= Side + 1; j++)
        for (int i = -2; i <= Side + 1; i++)
            ReadPoint(X(i), Z(j), out points[(j + 2) * stride + i + 2], source);

        Fraction quarter = Fraction.Of(0.25);
        for (int j = 0; j < Side; j++)
        for (int i = 0; i < Side; i++)
        {
            int k = (j + 2) * stride + i + 2, p = j * Side + i;
            var a = points[k];
            block.Grid[p] = a;
            if (!a.IsWet) continue;
            bool interior = i > 0 && j > 0 && i <= BlockCells && j <= BlockCells;
            if (interior) block.Wet++;
            block.IceMeters[p] = source.SampleSurfaceIceMeters(X(i), Z(j));

            bool wetW = points[k - 2].IsWet;
            bool wetE = points[k + 2].IsWet;
            bool wetN = points[k - 2 * stride].IsWet;
            bool wetS = points[k + 2 * stride].IsWet;
            var w = wetW ? points[k - 2] : a;
            var e = wetE ? points[k + 2] : a;
            var n = wetN ? points[k - 2 * stride] : a;
            var s = wetS ? points[k + 2 * stride] : a;

            // Centered +/-0.5 m velocity differences scaled to per-0.25 m step (0.25x two-sided = 1.0 m span,
            // 0.5x one-sided bank = 0.5 m span). strainTimesDxMps = |S| * dx (m/s), yielding 0.4 * |S| * min(dx, h).
            Fraction scaleX = wetW && wetE ? quarter : Half;
            Fraction scaleZ = wetN && wetS ? quarter : Half;
            Fraction dux = (e.VelXMps - w.VelXMps).Mps() * scaleX;
            Fraction dvx = (e.VelZMps - w.VelZMps).Mps() * scaleX;
            Fraction duz = (s.VelXMps - n.VelXMps).Mps() * scaleZ;
            Fraction dvz = (s.VelZMps - n.VelZMps).Mps() * scaleZ;
            Fraction strainTimesDxMps = (Fraction.Of(2) * (Square(dux) + Square(dvz)) + Square(dvx + duz)).Sqrt();
            var speed = SpeedMps.Mps(strainTimesDxMps * Fraction.Of(0.4) *
                (Meter.Min(CellSizeMeters, a.WaterDepthMeters) / CellSizeMeters));
            var roughness = FroudeNumber.From(speed, a.WaterDepthMeters).Number().Limit01();
            block.Grid[p] = new DynamicWaterSample(a.BedElevMeters, a.WaterDepthMeters, a.VelXMps, a.VelZMps,
                a.SpeedMps, a.FroudeNumber, roughness, a.ObstacleLiftMeters);
            if (!interior || roughness <= Fraction.Zero || block.IceMeters[p].Meters() > Fraction.Zero) continue;
            var down = a.VelXMps.Mps().Abs() >= a.VelZMps.Mps().Abs()
                ? (a.VelXMps > SpeedMps.Zero ? (points[k + 1].IsWet ? points[k + 1] : a) : (points[k - 1].IsWet ? points[k - 1] : a))
                : (a.VelZMps > SpeedMps.Zero ? (points[k + stride].IsWet ? points[k + stride] : a) : (points[k - stride].IsWet ? points[k - stride] : a));
            bool jump = a.FroudeNumber.Number() > Fraction.One && down.FroudeNumber.Number() < Fraction.One;
            block.Spray.Add(new DynamicWaterTurbulenceEmitter(X(i), a.WaterSurfaceMeters, Z(j),
                a.VelXMps, speed, a.VelZMps, roughness, a.FroudeNumber, a.WaterDepthMeters, a.SpeedMps, jump));
        }
        block.HasWater = block.Wet > 0;
        if (controls != null)
        {
            block.Controls = WaterVisualCell.Project(controls, Origin(bx), Origin(bz), _terrain.ValleyDatumAslMeters,
                out int wet, out bool anyAvailable);
            if (block.Wet > 0 && !anyAvailable) return null;
            block.HasWater = wet > 0;
        }
        return block;
    }

    public void UpdateFocus(Meter playerXMeters, Meter playerZMeters)
        => UpdateFocus(playerXMeters, playerZMeters, Meter.Create(44), WorldGrid.L3Meters);

    public void UpdateFocus(Meter playerXMeters, Meter playerZMeters, Meter activeRadiusMeters, Meter unloadRadiusMeters)
        => PrepareFocus(playerXMeters, playerZMeters, activeRadiusMeters, unloadRadiusMeters, null)();

    /// <summary>Project off thread. Install the complete set between render frames.</summary>
    public Action PrepareFocus(Meter playerXMeters, Meter playerZMeters, ILiveWaterView view)
        => PrepareFocus(playerXMeters, playerZMeters, Meter.Create(44), WorldGrid.L3Meters, view);

    private Action PrepareFocus(
        Meter playerXMeters, Meter playerZMeters, Meter activeRadiusMeters,
        Meter unloadRadiusMeters, ILiveWaterView? view)
    {
        long capturedEpoch;
        Dictionary<(int X, int Z), Projection> old;
        lock (_view)
        {
            capturedEpoch = ++_viewEpoch;
            old = _focus.ByKey;
        }

        bool isLive = view != null;
        Meter range = Meter.Max(activeRadiusMeters, unloadRadiusMeters);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int surfaceRevision = SurfaceStateRevision;
            ILiveWaterView? source = view ?? _terrain.Unified2mHydrology;
            int sourceRevision = isLive ? source!.PublicationRevision : _terrain.WaterStageRevision;
            var next = new Dictionary<(int X, int Z), Projection>();
            var requests = new List<(int X, int Z)>();
            if (source != null)
            for (int z = Block(playerZMeters - range); z <= Block(playerZMeters + range); z++)
            for (int x = Block(playerXMeters - range); x <= Block(playerXMeters + range); x++)
            {
                Meter ox = Origin(x), oz = Origin(z);
                Meter distance = Distance(
                    playerXMeters - playerXMeters.LimitTo(ox, ox + BlockSpanMeters),
                    playerZMeters - playerZMeters.LimitTo(oz, oz + BlockSpanMeters));
                old.TryGetValue((x, z), out var block);
                if (distance > (block == null ? activeRadiusMeters : range)) continue;
                if (block != null
                    && block.SourceRevision == sourceRevision
                    && block.SurfaceRevision == surfaceRevision
                    && block.IsLiveView == isLive)
                {
                    next[(x, z)] = block;
                }
                else if (Wet(ox, oz, source))
                {
                    requests.Add((x, z));
                }
            }
            var controls = requests.Count > 0 ? source?.CaptureWaterControls() : null;
            var built = new Projection?[requests.Count];
            int invalidated = 0;
            Parallel.For(0, requests.Count, i =>
            {
                var builtBlock = Build(requests[i].X, requests[i].Z, sourceRevision, surfaceRevision, isLive, source!, controls);
                if (builtBlock == null) Interlocked.Exchange(ref invalidated, 1);
                built[i] = builtBlock;
            });
            int latestSurfaceRevision = SurfaceStateRevision;
            int latestSourceRevision = isLive ? source!.PublicationRevision : _terrain.WaterStageRevision;
            if (Volatile.Read(ref invalidated) == 0 && latestSourceRevision == sourceRevision && latestSurfaceRevision == surfaceRevision)
            {
                for (int i = 0; i < requests.Count; i++) next[requests[i]] = built[i]!;
                var prepared = FocusState.FromDictionary(next);
                return () =>
                {
                    lock (_view)
                    {
                        if (_viewEpoch == capturedEpoch)
                            Volatile.Write(ref _focus, prepared);
                    }
                };
            }
            if (isLive && Volatile.Read(ref invalidated) != 0)
                return static () => { };
        }
        return static () => { };
    }

    public void CopyActiveBlockSnapshots(List<DynamicWaterBlockSnapshot> destination)
    {
        destination.Clear();
        foreach (var entry in CurrentFocus.Ordered)
        {
            var b = entry.Block;
            _revisions.TryGetValue(entry.Key, out int revision);
            destination.Add(new DynamicWaterBlockSnapshot(
                entry.Key.X, entry.Key.Z, Origin(entry.Key.X), Origin(entry.Key.Z),
                BlockSpanMeters, CellSizeMeters, BlockCells, b.ProjectionVersion, b.HasWater, b.Wet, revision));
        }
    }

    public void CollectTurbulenceEmitters(
        List<DynamicWaterTurbulenceEmitter> output,
        Meter focusXMeters,
        Meter focusZMeters,
        Meter maxRadiusMeters,
        int maxCount = 512,
        Fraction? minIntensityFrac = null)
        => Collect(output, focusXMeters, focusZMeters, maxRadiusMeters, maxCount, minIntensityFrac ?? Fraction.Of(0.18), sortByProximity: true);

    /// <summary>
    /// Copies nearby turbulent water emitters (capped at 26 m radius, ordered nearest-first)
    /// for audio boost and spray generation independent of visual FX LOD state.
    /// </summary>
    public void CopyJumpEmitters(
        List<DynamicWaterTurbulenceEmitter> output,
        Meter focusXMeters,
        Meter focusZMeters,
        Meter maxRadiusMeters,
        int maxCount = 512,
        Fraction? minIntensityFrac = null)
    {
        Meter cappedRadius = Meter.Min(Meter.Max(Meter.Zero, maxRadiusMeters), MaxJumpEmitterRadiusMeters);
        Collect(output, focusXMeters, focusZMeters, cappedRadius, maxCount, minIntensityFrac ?? Fraction.Of(0.18), sortByProximity: true);
    }

    private void Collect(
        List<DynamicWaterTurbulenceEmitter> output,
        Meter x,
        Meter z,
        Meter? radius,
        int limit,
        Fraction minimum,
        bool sortByProximity)
    {
        output.Clear();
        if (limit <= 0) return;

        var orderedBlocks = CurrentFocus.Ordered;
        if (!sortByProximity || radius == null)
        {
            for (int bi = 0; bi < orderedBlocks.Length; bi++)
            {
                var spray = orderedBlocks[bi].Block.Spray;
                for (int si = 0; si < spray.Count; si++)
                {
                    var point = spray[si];
                    if (point.TurbulenceFrac < minimum) continue;
                    if (radius != null && Distance(point.XMeters - x, point.ZMeters - z) > radius.Value) continue;
                    output.Add(point);
                    if (output.Count >= limit) return;
                }
            }
            return;
        }

        Meter maxR = radius.Value;
        Fraction maxRSq = Square(maxR.Meters());
        var candidates = new List<(Fraction DistSq, int Order, DynamicWaterTurbulenceEmitter Emitter)>();
        int orderIndex = 0;
        for (int bi = 0; bi < orderedBlocks.Length; bi++)
        {
            var spray = orderedBlocks[bi].Block.Spray;
            for (int si = 0; si < spray.Count; si++)
            {
                var point = spray[si];
                if (point.TurbulenceFrac < minimum) continue;
                Fraction dx = (point.XMeters - x).Meters();
                Fraction dz = (point.ZMeters - z).Meters();
                Fraction distSq = dx * dx + dz * dz;
                if (distSq > maxRSq) continue;
                candidates.Add((distSq, orderIndex++, point));
            }
        }

        candidates.Sort(static (a, b) =>
        {
            int cmp = a.DistSq.CompareTo(b.DistSq);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        int count = Math.Min(limit, candidates.Count);
        for (int i = 0; i < count; i++)
            output.Add(candidates[i].Emitter);
    }

    /// <summary>
    /// Read-only display cells in row-major order with a one-control halo. Each axis
    /// has VisualCellsSide entries centered (index - 0.5) * 0.5 m from the block origin.
    /// Use TrySampleDynamic for point contacts.
    /// </summary>
    public bool TryGetBlockVisualCells(int bx, int bz, out ReadOnlyMemory<WaterVisualCell> cells)
        => TryGetBlockVisualData(bx, bz, out cells, out _, out _);

    /// <summary>Read one publication, including the point-grid halo that registers the render bed.</summary>
    public bool TryGetBlockVisualData(
        int bx, int bz,
        out ReadOnlyMemory<WaterVisualCell> cells,
        out ReadOnlyMemory<DynamicWaterSample> points,
        out ReadOnlyMemory<Meter> iceMeters)
    {
        if (View.TryGetValue((bx, bz), out var block) && block.Controls is { } data)
        {
            cells = data;
            points = block.Grid;
            iceMeters = block.IceMeters;
            return true;
        }
        cells = default;
        points = default;
        iceMeters = default;
        return false;
    }

    private static Meter ComputeSnowDepthMeters(Meter sweMeters, Fraction dayOfYear, TempC airTempC)
    {
        if (sweMeters <= Meter.Zero) return Meter.Zero;
        Meter depth = sweMeters;
        for (int i = 0; i < 2; i++)
        {
            DensityKgPerM3 bulkDensity = RockiesWeatherModel.ComputeSnowBulkDensityKgPerM3(depth, dayOfYear, airTempC);
            depth = sweMeters * (UnifiedWatershedConstants.WaterDensityKgPerM3 / bulkDensity);
        }
        return depth;
    }

    public bool FillBlockSurfaceStateArrays(
        int bx, int bz,
        Meter[] snowDepthMeters,
        Fraction[] subsurfaceWetnessFrac,
        Meter[] depositMeters)
    {
        if (!View.ContainsKey((bx, bz))) return false;
        var water = _terrain.Unified2mHydrology;
        if (water == null)
        {
            Array.Clear(snowDepthMeters, 0, BlockCells * BlockCells);
            Array.Clear(subsurfaceWetnessFrac, 0, BlockCells * BlockCells);
            Array.Clear(depositMeters, 0, BlockCells * BlockCells);
            return true;
        }

        // Cache air temperature once per 2 m L0 parent cell (8 x 8 cells per 16 m block) instead of 4,096 weather queries.
        const int subPerL0 = 8; // 2.0 m / 0.25 m
        const int l0PerBlock = BlockCells / subPerL0;
        var tempValid = new bool[l0PerBlock * l0PerBlock];
        var tempCache = new TempC[l0PerBlock * l0PerBlock];
        var weather = _terrain.Weather;
        WorldTimeSeconds simTime = WorldTimeSeconds.Seconds(weather.SimTimeSeconds.Seconds());
        Fraction dayOfYear = weather.DayOfYear;
        Meter ox = Origin(bx);
        Meter oz = Origin(bz);

        for (int j = 0; j < BlockCells; j++)
        {
            Meter wz = oz + Center(j);
            int l0z = j / subPerL0;
            for (int i = 0; i < BlockCells; i++)
            {
                int k = j * BlockCells + i;
                Meter wx = ox + Center(i);
                if (!water.TrySampleAt(wx, wz, out var swe, out var saturation, out _, out _, out _, out _))
                {
                    snowDepthMeters[k] = Meter.Zero;
                    subsurfaceWetnessFrac[k] = Fraction.Zero;
                    depositMeters[k] = Meter.Zero;
                    continue;
                }

                Meter delta = SampleBedDeltaMeters(wx, wz);
                if (water.TrySampleBedDeltaMeters(wx, wz, out var dz)) delta += dz;
                Meter depth = Meter.Zero;
                if (swe > Meter.Zero)
                {
                    int cacheIdx = l0z * l0PerBlock + (i / subPerL0);
                    if (!tempValid[cacheIdx])
                    {
                        Meter cx = ox + WorldGrid.L0Meters * (Fraction.Of(i / subPerL0) + Half);
                        Meter cz = oz + WorldGrid.L0Meters * (Fraction.Of(l0z) + Half);
                        Meter elevAsl = _terrain.ElevationAt(cx, cz) + _terrain.ValleyDatumAslMeters;
                        tempCache[cacheIdx] = weather.SampleAt(cx, cz, elevAsl, simTime).AirTempC;
                        tempValid[cacheIdx] = true;
                    }
                    depth = ComputeSnowDepthMeters(swe, dayOfYear, tempCache[cacheIdx]);
                }

                snowDepthMeters[k] = depth;
                subsurfaceWetnessFrac[k] = saturation;
                depositMeters[k] = Meter.Max(Meter.Zero, delta);
            }
        }
        return true;
    }
}
