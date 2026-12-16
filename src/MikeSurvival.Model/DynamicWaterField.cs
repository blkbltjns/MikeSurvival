using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

/// <summary>Thread-safe immutable snapshot of player-placed <see cref="DynamicWaterField"/> logs and boulders.</summary>
public readonly struct DynamicWaterObstacleSnapshot
{
    public static readonly DynamicWaterObstacleSnapshot Empty = new(
        Array.Empty<DynamicWaterLogObstacle>(),
        Array.Empty<DynamicWaterBoulderObstacle>(),
        0);

    public DynamicWaterLogObstacle[] Logs { get; }
    public DynamicWaterBoulderObstacle[] Boulders { get; }
    public int ObstacleRevision { get; }

    public DynamicWaterObstacleSnapshot(
        DynamicWaterLogObstacle[] logs,
        DynamicWaterBoulderObstacle[] boulders,
        int obstacleRevision)
    {
        Logs = logs ?? Array.Empty<DynamicWaterLogObstacle>();
        Boulders = boulders ?? Array.Empty<DynamicWaterBoulderObstacle>();
        ObstacleRevision = obstacleRevision;
    }
}

/// <summary>Read-only watershed projections for rendering and explicit physical edits.</summary>
public sealed class DynamicWaterField
{
    public const int BlockCells = 64;
    public const int VisualCellsSide = BlockCells / 2 + 2;
    public static readonly Meter CellSizeMeters = Meter.Create(0.25);
    public static readonly Meter BlockSpanMeters = CellSizeMeters * Fraction.Of(BlockCells);
    private const int Side = BlockCells + 3;
    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly Fraction AreaShare = (CellSizeMeters / WorldGrid.L0Meters) * (CellSizeMeters / WorldGrid.L0Meters);
    private readonly TerrainField _terrain;
    private readonly RockiesGeologyField _geology;
    private readonly object _edits = new();
    private readonly object _view = new();
    private readonly Dictionary<(int X, int Z), Meter> _groundMeters = new();
    private readonly ConcurrentDictionary<(int X, int Z), int> _revisions = new();
    private readonly HashSet<CellCoord> _dirty = new();
    private readonly List<DynamicWaterLogObstacle> _logs = new();
    private readonly List<DynamicWaterBoulderObstacle> _boulders = new();
    private readonly ConcurrentDictionary<CellCoord, Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>> _geological = new();
    private Dictionary<(int X, int Z), Projection> _blocks = new();
    private int _bedRevision, _obstacleRevision, _nextId;

    internal DynamicWaterField(TerrainField terrain, RockiesGeologyField geology)
    {
        _terrain = terrain;
        _geology = geology;
    }

    private Dictionary<(int X, int Z), Projection> View => Volatile.Read(ref _blocks);
    public bool HasActiveBlocks => View.Count != 0;
    public int ActiveBlockCount => View.Count;
    public bool HasBedEdits => BedRevision != 0;
    public int BedRevision => Volatile.Read(ref _bedRevision);
    public int ObstacleRevision => Volatile.Read(ref _obstacleRevision);
    public int SurfaceStateRevision => unchecked(_terrain.Unified2mHydrologyRevision + BedRevision + ObstacleRevision);
    public IReadOnlyList<DynamicWaterLogObstacle> Logs { get { lock (_edits) return _logs.ToArray(); } }
    public IReadOnlyList<DynamicWaterBoulderObstacle> Boulders { get { lock (_edits) return _boulders.ToArray(); } }

    public DynamicWaterObstacleSnapshot SnapshotPlayerObstacles()
    {
        lock (_edits)
            return new DynamicWaterObstacleSnapshot(_logs.FindAll(l => l.SourceTag == 0).ToArray(),
                _boulders.FindAll(b => b.SourceTag == 0).ToArray(), ObstacleRevision);
    }

    private static int Block(Meter xMeters) => (xMeters / BlockSpanMeters).FloorToInt();
    private static Meter Origin(int b) => BlockSpanMeters * Fraction.Of(b);
    private static int Index(Meter xMeters) => (xMeters / CellSizeMeters).FloorToInt();
    private static Meter Center(int i) => CellSizeMeters * (Fraction.Of(i) + Half);
    private static Meter ParentCenter(int i) => WorldGrid.CoordCenterMeters(WorldGridLevel.L0, i);
    private static Fraction Square(Fraction value) => value * value;
    private static Meter Distance(Meter dx, Meter dz) =>
        CellSizeMeters * (Square(dx / CellSizeMeters) + Square(dz / CellSizeMeters)).Sqrt();

    public int GetMaxBedRevisionInBounds(Meter minXMeters, Meter maxXMeters, Meter minZMeters, Meter maxZMeters)
    {
        int maximum = 0;
        for (int z = Block(Meter.Min(minZMeters, maxZMeters)); z <= Block(Meter.Max(minZMeters, maxZMeters)); z++)
        for (int x = Block(Meter.Min(minXMeters, maxXMeters)); x <= Block(Meter.Max(minXMeters, maxXMeters)); x++)
            if (_revisions.TryGetValue((x,z), out int revision)) maximum = Math.Max(maximum, revision);
        return maximum;
    }

    public Meter SampleBedDeltaMeters(Meter xMeters, Meter zMeters)
    {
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
    private static Dictionary<(int X, int Z), Meter> Integrate(Meter left, Meter top, Meter right, Meter bottom,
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

    private void Apply(Dictionary<(int X,int Z),Meter> changes, WaterInputKind kind, Fraction sign)
    {
        if (changes.Count == 0) return;
        var inputs = new WaterColumnInput[changes.Count];
        int i = 0;
        foreach (var change in changes)
            inputs[i++] = new WaterColumnInput(kind, ParentCenter(change.Key.X), ParentCenter(change.Key.Z),
                change.Value * sign);
        _terrain.ApplyWaterInputs(inputs);
    }

    public void ModifyBed(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter deltaMeters)
    {
        if (radiusMeters <= Meter.Zero || deltaMeters == Meter.Zero) return;
        var points = new List<(Meter XMeters,Meter ZMeters,Meter DeltaMeters)>();
        Meter Edit(Meter x, Meter z)
        {
            Meter r = Distance(x-centerXMeters, z-centerZMeters);
            if (r >= radiusMeters) return Meter.Zero;
            Fraction u = Fraction.One - r / radiusMeters;
            Meter delta = deltaMeters * (u*u*(Fraction.Of(3)-Fraction.Of(2)*u));
            if (delta < Meter.Zero)
                delta = Meter.Max(delta, -_terrain.ValleyDatumAslMeters - _terrain.ElevationAt(x,z));
            if (delta == Meter.Zero) return Meter.Zero;
            points.Add((x,z,delta));
            return delta;
        }
        lock (_edits)
        {
            var changes = Integrate(centerXMeters-radiusMeters, centerZMeters-radiusMeters,
                centerXMeters+radiusMeters, centerZMeters+radiusMeters, Edit);
            if (points.Count == 0) return;
            Apply(changes, WaterInputKind.Earth, Fraction.One);
            int revision = Interlocked.Increment(ref _bedRevision);
            foreach (var (x,z,delta) in points)
            {
                _groundMeters[(Index(x),Index(z))] = SampleBedDeltaMeters(x,z) + delta;
                _revisions[(Block(x),Block(z))] = revision;
                _dirty.Add(CellCoord.FromWorld(x,z));
            }
        }
    }

    public void AddWaterVolume(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters, Meter depthMeters)
    {
        if (radiusMeters <= Meter.Zero || depthMeters.Meters() == Fraction.Zero) return;
        var changes = Integrate(centerXMeters-radiusMeters, centerZMeters-radiusMeters,
            centerXMeters+radiusMeters, centerZMeters+radiusMeters, (x,z) =>
                Distance(x-centerXMeters,z-centerZMeters) <= radiusMeters ? depthMeters : Meter.Zero);
        Apply(changes, WaterInputKind.Liquid, Fraction.One);
    }

    public void FillToSurfaceElevation(Meter minXMeters, Meter minZMeters, Meter maxXMeters, Meter maxZMeters,
        Meter surfaceElevationMeters)
    {
        var CellSizeMeters = WorldGrid.L0Meters;
        if (minXMeters >= maxXMeters || minZMeters >= maxZMeters) return;
        var inputs = new List<WaterColumnInput>();
        Fraction Coverage(Meter center, Meter min, Meter max) =>
            ((Meter.Min(max,center+CellSizeMeters*Half) - Meter.Max(min,center-CellSizeMeters*Half)) / CellSizeMeters).Limit01();
        for (int z = WorldGrid.WorldToCoord(WorldGridLevel.L0,minZMeters);
             z <= WorldGrid.WorldToCoord(WorldGridLevel.L0,maxZMeters); z++)
        for (int x = WorldGrid.WorldToCoord(WorldGridLevel.L0,minXMeters);
             x <= WorldGrid.WorldToCoord(WorldGridLevel.L0,maxXMeters); x++)
        {
            var wx = ParentCenter(x);
            var wz = ParentCenter(z);
            Fraction coverage = Coverage(wx,minXMeters,maxXMeters) * Coverage(wz,minZMeters,maxZMeters);
            if (coverage > Fraction.Zero)
                inputs.Add(new WaterColumnInput(WaterInputKind.Fill, wx, wz,
                    surfaceElevationMeters + _terrain.ValleyDatumAslMeters, coverage));
        }
        _terrain.ApplyWaterInputs(inputs.ToArray());
    }

    private static Meter LogDistance(DynamicWaterLogObstacle log, Meter x, Meter z, bool includeEnds)
    {
        Meter dx = log.EndXMeters-log.StartXMeters, dz = log.EndZMeters-log.StartZMeters;
        Fraction ux = dx / CellSizeMeters, uz = dz / CellSizeMeters;
        Fraction length2 = ux*ux + uz*uz;
        Fraction t = length2 > Fraction.Zero
            ? (((x-log.StartXMeters)/CellSizeMeters)*ux + ((z-log.StartZMeters)/CellSizeMeters)*uz)/length2 : Fraction.Zero;
        if (!includeEnds && (t < Fraction.Zero || t > Fraction.One)) return log.RadiusMeters;
        return Distance(x-log.StartXMeters-dx*t.Limit01(), z-log.StartZMeters-dz*t.Limit01());
    }

    private static Meter Profile(Meter r, Meter radius, Meter height)
        => r >= radius ? Meter.Zero : height * (Fraction.One - Square(r / radius)).Sqrt();

    private void Displace(DynamicWaterLogObstacle log, Fraction sign)
    {
        Meter r = log.RadiusMeters;
        var cells = Integrate(Meter.Min(log.StartXMeters,log.EndXMeters)-r, Meter.Min(log.StartZMeters,log.EndZMeters)-r,
            Meter.Max(log.StartXMeters,log.EndXMeters)+r, Meter.Max(log.StartZMeters,log.EndZMeters)+r,
            (x,z) => Profile(LogDistance(log,x,z,false), r, r+r) * (Fraction.One-log.UnderGapFrac));
        Apply(cells, WaterInputKind.Obstacle, sign);
    }

    private void Displace(DynamicWaterBoulderObstacle rock, Fraction sign)
    {
        Meter x = rock.CenterXMeters, z = rock.CenterZMeters, r = rock.RadiusMeters;
        Apply(Integrate(x-r,z-r,x+r,z+r,
            (wx,wz) => Profile(Distance(wx-x,wz-z),r,rock.HeightMeters)), WaterInputKind.Obstacle, sign);
    }

    public DynamicWaterLogObstacle AddLog(Meter startXMeters, Meter startZMeters, Meter endXMeters, Meter endZMeters,
        int sourceTag = 0) => AddLog(startXMeters,startZMeters,endXMeters,endZMeters,Meter.Create(0.24),Fraction.Zero,sourceTag);

    public DynamicWaterLogObstacle AddLog(Meter startXMeters, Meter startZMeters, Meter endXMeters, Meter endZMeters,
        Meter radiusMeters, Fraction underGapFrac, int sourceTag = 0)
    {
        if (radiusMeters <= Meter.Zero) throw new ArgumentOutOfRangeException(nameof(radiusMeters));
        if (startXMeters == endXMeters && startZMeters == endZMeters) throw new ArgumentException("A log needs distinct endpoints.");
        Meter baseMeters = _terrain.ElevationAt((startXMeters+endXMeters)*Half,(startZMeters+endZMeters)*Half);
        lock (_edits)
        {
            var log = new DynamicWaterLogObstacle(_nextId+1,sourceTag,
                startXMeters,startZMeters,endXMeters,endZMeters,radiusMeters,underGapFrac.Limit01(),baseMeters+radiusMeters);
            if (sourceTag == 0) Displace(log, Fraction.One);
            ++_nextId;
            _logs.Add(log);
            Interlocked.Increment(ref _obstacleRevision);
            return log;
        }
    }

    public DynamicWaterBoulderObstacle AddBoulder(Meter centerXMeters, Meter centerZMeters, int sourceTag = 0)
        => AddBoulder(centerXMeters,centerZMeters,Meter.Create(0.95),Meter.Create(0.55),sourceTag);

    public DynamicWaterBoulderObstacle AddBoulder(Meter centerXMeters, Meter centerZMeters,
        Meter radiusMeters, Meter heightMeters, int sourceTag = 0)
    {
        if (radiusMeters <= Meter.Zero || heightMeters <= Meter.Zero) throw new ArgumentOutOfRangeException();
        Meter baseMeters = _terrain.ElevationAt(centerXMeters,centerZMeters);
        lock (_edits)
        {
            var rock = new DynamicWaterBoulderObstacle(_nextId+1,sourceTag,
                centerXMeters,centerZMeters,radiusMeters,heightMeters,baseMeters);
            if (sourceTag == 0) Displace(rock, Fraction.One);
            ++_nextId;
            _boulders.Add(rock);
            Interlocked.Increment(ref _obstacleRevision);
            return rock;
        }
    }

    public int RemoveObstaclesByTag(int sourceTag)
    {
        if (sourceTag == 0) return 0;
        lock (_edits)
        {
            int n = _logs.RemoveAll(l => l.SourceTag == sourceTag) + _boulders.RemoveAll(b => b.SourceTag == sourceTag);
            if (n > 0) Interlocked.Increment(ref _obstacleRevision);
            return n;
        }
    }

    public bool RemoveNearestPlayerObstacle(Meter xMeters, Meter zMeters)
        => RemoveNearestPlayerObstacle(xMeters,zMeters,Meter.Create(2.5));

    public bool RemoveNearestPlayerObstacle(Meter xMeters, Meter zMeters, Meter maxRadiusMeters)
    {
        // A nearby obstacle can belong to the watershed on the other side
        // of a divide. Only withdraw displacement from a published owner.
        bool Available(Meter x, Meter z) => _terrain.Unified2mHydrology == null ||
            _terrain.TrySampleUnified2mSurfaceWater(x, z, out _, out _, out _, out _);
        int log = -1, rock = -1;
        lock (_edits)
        {
            for (int i = 0; i < _logs.Count; i++)
            {
                if (_logs[i].SourceTag != 0) continue;
                Meter d = LogDistance(_logs[i],xMeters,zMeters,true);
                if (d <= maxRadiusMeters && Available((_logs[i].StartXMeters + _logs[i].EndXMeters)*Half,
                    (_logs[i].StartZMeters + _logs[i].EndZMeters)*Half)) { log = i; maxRadiusMeters = d; }
            }
            for (int i = 0; i < _boulders.Count; i++)
            {
                var b = _boulders[i];
                if (b.SourceTag != 0) continue;
                Meter d = Distance(xMeters-b.CenterXMeters,zMeters-b.CenterZMeters);
                if (d <= maxRadiusMeters && Available(b.CenterXMeters,b.CenterZMeters)) { rock = i; maxRadiusMeters = d; }
            }
            if (rock >= 0)
            {
                Displace(_boulders[rock],-Fraction.One);
                _boulders.RemoveAt(rock);
            }
            else if (log >= 0)
            {
                Displace(_logs[log],-Fraction.One);
                _logs.RemoveAt(log);
            }
            else return false;
            Interlocked.Increment(ref _obstacleRevision);
        }
        return true;
    }

    private Dictionary<(int X, int Z), List<GeologyBuriedBoulder>> Catalogue(CellCoord cell)
    {
        var result = new List<GeologyBuriedBoulder>();
        var x = WorldGrid.CoordMinMeters(WorldGridLevel.L3,cell.CellX);
        var z = WorldGrid.CoordMinMeters(WorldGridLevel.L3,cell.CellZ);
        _geology.CollectBuriedBouldersInBounds(x,z,x+WorldGrid.L3Meters,z+WorldGrid.L3Meters,result,_terrain.RawElevationAt);
        foreach (var deposit in _terrain.LocalFluvialErosion.StageBCoverage.GetOrSolveL3Container(cell.CellX,cell.CellZ).Rocks)
            result.Add(deposit.Block);
        // Index candidate footprints, including the footprint of a released
        // core. Exposure and settling are measured against the current bed.
        var index = new Dictionary<(int X, int Z), List<GeologyBuriedBoulder>>();
        foreach (var rock in result)
        {
            Meter radius = Meter.Max(rock.RadiusMeters,rock.SettleAtBed(rock.BaseElevMeters).RadiusMeters);
            int lastX = WorldGrid.WorldToCoord(WorldGridLevel.L0,rock.XMeters+radius);
            int lastZ = WorldGrid.WorldToCoord(WorldGridLevel.L0,rock.ZMeters+radius);
            for (int iz = WorldGrid.WorldToCoord(WorldGridLevel.L0,rock.ZMeters-radius); iz <= lastZ; iz++)
            for (int ix = WorldGrid.WorldToCoord(WorldGridLevel.L0,rock.XMeters-radius); ix <= lastX; ix++)
            {
                if (!index.TryGetValue((ix,iz),out var bucket)) index[(ix,iz)] = bucket = new();
                bucket.Add(rock);
            }
        }
        return index;
    }

    public WaterSample SampleNaturalPointWater(Meter xMeters, Meter zMeters, ILiveWaterView? view = null)
    {
        _terrain.SampleWatershedCell(xMeters,zMeters,out Meter bedMeters,out var water,out _,view:view);
        return ResolveNaturalPointWater(xMeters,zMeters,bedMeters,in water);
    }

    internal WaterSample ResolveNaturalPointWater(Meter xMeters, Meter zMeters, Meter bedMeters, in WaterSample water)
    {
        if (!water.IsSubmerged) return water;
        Meter lift = Meter.Zero;
        var key = CellCoord.FromWorld(xMeters,zMeters);
        if (!_geological.TryGetValue(key,out var page)) page = _geological.GetOrAdd(key,Catalogue);
        var tile = (WorldGrid.WorldToCoord(WorldGridLevel.L0,xMeters), WorldGrid.WorldToCoord(WorldGridLevel.L0,zMeters));
        if (page.TryGetValue(tile,out var cores))
        foreach (var core in cores)
        {
            Meter dx = (xMeters-core.XMeters).Abs(), dz = (zMeters-core.ZMeters).Abs();
            var released = core.SettleAtBed(core.BaseElevMeters);
            if (dx >= released.RadiusMeters || dz >= released.RadiusMeters) continue;
            Meter anchor = _terrain.ElevationAt(core.XMeters,core.ZMeters);
            var rock = core.SettleAtBed(anchor);
            Meter height = rock.IsDeposit ? rock.ExposedHeightMeters :
                Meter.Min(rock.HeightMeters,Meter.Max(Meter.Zero,rock.TopElevMeters-anchor));
            lift = Meter.Max(lift, Profile(Distance(dx,dz),rock.RadiusMeters,height));
        }
        if (_boulders.Count > 0)
            lock (_edits)
                foreach (var b in _boulders)
                    if (b.SourceTag == 0)
                        lift = Meter.Max(lift,Profile(Distance(xMeters-b.CenterXMeters,zMeters-b.CenterZMeters),
                            b.RadiusMeters,b.HeightMeters));
        Meter floor = bedMeters + lift;
        Meter depth = water.WaterSurfaceMeters-floor;
        if (depth.Meters() <= Fraction.Zero) return WaterSample.Dry(floor, water.BedCarveMeters);
        return new WaterSample(water.WaterSurfaceMeters,depth,water.ChannelWidthMeters,water.BedCarveMeters,
            water.CurrentSpeedMps,water.DischargeM3PerSec,water.FlowDirX,water.FlowDirZ,water.WetnessFrac,
            water.SlopeFrac,FroudeNumber.From(water.CurrentSpeedMps,depth));
    }

    public bool TrySampleWater(Meter xMeters, Meter zMeters, out WaterSample sample)
    {
        sample = SampleNaturalPointWater(xMeters,zMeters);
        return sample.IsSubmerged;
    }

    public Meter SampleIceThicknessMeters(Meter xMeters, Meter zMeters) => _terrain.SampleSurfaceIceMeters(xMeters,zMeters);

    private sealed class Projection
    {
        public int Revision, Wet;
        public bool HasWater;
        public WaterVisualCell[]? Controls;
        public readonly DynamicWaterSample[] Grid = new DynamicWaterSample[Side*Side];
        public readonly Meter[] IceMeters = new Meter[Side*Side];
        public readonly List<DynamicWaterTurbulenceEmitter> Spray = new();
    }

    private bool ReadPoint(Meter x, Meter z, out DynamicWaterSample sample, ILiveWaterView? view = null)
    {
        bool found = _terrain.SampleWatershedCell(x,z,out var bed,out var water,out _,measureSection:false,view:view);
        var point = ResolveNaturalPointWater(x,z,bed,in water);
        Meter floor = point.WaterSurfaceMeters - point.WaterDepthMeters;
        sample = new DynamicWaterSample(floor,point.WaterDepthMeters,point.CurrentSpeedMps*point.FlowDirX,
            point.CurrentSpeedMps*point.FlowDirZ,point.CurrentSpeedMps,point.FroudeNumber,Fraction.Zero,
            Meter.Max(Meter.Zero,floor-bed));
        return found;
    }

    public bool TrySampleDynamic(Meter xMeters, Meter zMeters, out DynamicWaterSample sample)
        => ReadPoint(xMeters,zMeters,out sample);

    private bool Wet(Meter x, Meter z, ILiveWaterView? view)
    {
        for (int j = 0; j <= (BlockSpanMeters/WorldGrid.L0Meters).FloorToInt(); j++)
        for (int i = 0; i <= (BlockSpanMeters/WorldGrid.L0Meters).FloorToInt(); i++)
        {
            Meter sx=x+WorldGrid.L0Meters*Fraction.Of(i), sz=z+WorldGrid.L0Meters*Fraction.Of(j);
            if (view != null ? view.HasSurfaceWater(sx,sz)
                : _terrain.TrySampleUnified2mSurfaceWater(sx,sz,out var depth,out _,out _,out _) && depth.Meters()>Fraction.Zero)
                return true;
        }
        return false;
    }

    private Projection Build(int bx, int bz, int revision, ILiveWaterView? view, WaterControlReader? controls)
    {
        var block = new Projection { Revision = revision };
        const int stride = Side + 2;
        var points = new DynamicWaterSample[stride*stride];
        Meter X(int i) => Origin(bx)+CellSizeMeters*Fraction.Of(i-1);
        Meter Z(int j) => Origin(bz)+CellSizeMeters*Fraction.Of(j-1);
        for (int j = -1; j <= Side; j++)
        for (int i = -1; i <= Side; i++)
            ReadPoint(X(i),Z(j),out points[(j+1)*stride+i+1],view);

        for (int j = 0; j < Side; j++)
        for (int i = 0; i < Side; i++)
        {
            int k = (j+1)*stride+i+1, p = j*Side+i;
            var a = points[k];
            block.Grid[p] = a;
            if (!a.IsWet) continue;
            bool interior = i > 0 && j > 0 && i <= BlockCells && j <= BlockCells;
            if (interior) block.Wet++;
            block.IceMeters[p] = view?.SampleSurfaceIceMeters(X(i),Z(j)) ?? SampleIceThicknessMeters(X(i),Z(j));
            var w = points[k-1].IsWet ? points[k-1] : a;
            var e = points[k+1].IsWet ? points[k+1] : a;
            var n = points[k-stride].IsWet ? points[k-stride] : a;
            var s = points[k+stride].IsWet ? points[k+stride] : a;
            Fraction strain = (Fraction.Of(2)*(Square((e.VelXMps-w.VelXMps).Mps())+
                Square((s.VelZMps-n.VelZMps).Mps())) +
                Square(((e.VelZMps-w.VelZMps)+(s.VelXMps-n.VelXMps)).Mps())).Sqrt();
            var speed = SpeedMps.Mps(strain * Fraction.Of(0.4) * Half *
                (Meter.Min(CellSizeMeters,a.WaterDepthMeters)/CellSizeMeters));
            var roughness = FroudeNumber.From(speed,a.WaterDepthMeters).Number().Limit01();
            block.Grid[p] = new DynamicWaterSample(a.BedElevMeters,a.WaterDepthMeters,a.VelXMps,a.VelZMps,
                a.SpeedMps,a.FroudeNumber,roughness,a.ObstacleLiftMeters);
            if (!interior || roughness <= Fraction.Zero || block.IceMeters[p].Meters() > Fraction.Zero) continue;
            var down = a.VelXMps.Mps().Abs() >= a.VelZMps.Mps().Abs()
                ? (a.VelXMps > SpeedMps.Zero ? e : w) : (a.VelZMps > SpeedMps.Zero ? s : n);
            bool jump = a.FroudeNumber.Number() > Fraction.One && down.FroudeNumber.Number() < Fraction.One;
            block.Spray.Add(new DynamicWaterTurbulenceEmitter(X(i),a.WaterSurfaceMeters,Z(j),
                a.VelXMps,speed,a.VelZMps,roughness,a.FroudeNumber,a.WaterDepthMeters,a.SpeedMps,jump));
        }
        block.HasWater = block.Wet > 0;
        if (controls != null)
        {
            block.Controls = WaterVisualCell.Project(controls,Origin(bx),Origin(bz),_terrain.ValleyDatumAslMeters,out int wet);
            block.HasWater = wet > 0;
        }
        return block;
    }

    public void UpdateFocus(Meter playerXMeters, Meter playerZMeters)
        => UpdateFocus(playerXMeters,playerZMeters,Meter.Create(44),WorldGrid.L3Meters);

    public void UpdateFocus(Meter playerXMeters, Meter playerZMeters, Meter activeRadiusMeters, Meter unloadRadiusMeters)
        => PrepareFocus(playerXMeters,playerZMeters,activeRadiusMeters,unloadRadiusMeters,null)();

    /// <summary>Project off thread. Install the complete set between render frames.</summary>
    public Action PrepareFocus(Meter playerXMeters,Meter playerZMeters,ILiveWaterView view)
        => PrepareFocus(playerXMeters,playerZMeters,Meter.Create(44),WorldGrid.L3Meters,view);

    private Action PrepareFocus(Meter playerXMeters,Meter playerZMeters,Meter activeRadiusMeters,
        Meter unloadRadiusMeters,ILiveWaterView? view)
    {
        lock (_view)
        {
            var old = View;
            var next = new Dictionary<(int X,int Z),Projection>();
            int revision = view == null ? _terrain.WaterStageRevision : ~view.PublicationRevision;
            var requests = new List<(int X,int Z)>();
            Meter range = Meter.Max(activeRadiusMeters,unloadRadiusMeters);
            if (_terrain.Unified2mHydrology != null)
            for (int z = Block(playerZMeters-range); z <= Block(playerZMeters+range); z++)
            for (int x = Block(playerXMeters-range); x <= Block(playerXMeters+range); x++)
            {
                Meter ox = Origin(x), oz = Origin(z);
                Meter distance = Distance(playerXMeters-playerXMeters.LimitTo(ox,ox+BlockSpanMeters),
                                          playerZMeters-playerZMeters.LimitTo(oz,oz+BlockSpanMeters));
                old.TryGetValue((x,z),out var block);
                if (distance > (block == null ? activeRadiusMeters : range)) continue;
                if (block != null && block.Revision == revision) next[(x,z)] = block;
                else if (Wet(ox,oz,view)) requests.Add((x,z));
            }
            var built = new Projection[requests.Count];
            var source = view != null ? view as IWaterControlSource : _terrain.Unified2mHydrology as IWaterControlSource;
            var controls = source?.CaptureWaterControls();
            Parallel.For(0,requests.Count,i => built[i] = Build(requests[i].X,requests[i].Z,revision,view,controls));
            for (int i = 0; i < requests.Count; i++) next[requests[i]] = built[i];
            return () => Volatile.Write(ref _blocks,next);
        }
    }

    public void CopyActiveBlockSnapshots(List<DynamicWaterBlockSnapshot> destination)
    {
        destination.Clear();
        foreach (var pair in View)
        {
            var b = pair.Value;
            _revisions.TryGetValue(pair.Key,out int revision);
            destination.Add(new DynamicWaterBlockSnapshot(pair.Key.X,pair.Key.Z,Origin(pair.Key.X),Origin(pair.Key.Z),
                BlockSpanMeters,CellSizeMeters,BlockCells,b.Revision,b.HasWater,b.Wet,revision));
        }
    }

    public void CollectTurbulenceEmitters(List<DynamicWaterTurbulenceEmitter> output,
        int maxCount = 512, Fraction? minIntensityFrac = null)
        => Collect(output,Meter.Zero,Meter.Zero,null,maxCount,minIntensityFrac ?? Fraction.Of(0.18));

    public void CollectTurbulenceEmitters(List<DynamicWaterTurbulenceEmitter> output,Meter focusXMeters,
        Meter focusZMeters,Meter maxRadiusMeters,int maxCount = 512,Fraction? minIntensityFrac = null)
        => Collect(output,focusXMeters,focusZMeters,maxRadiusMeters,maxCount,minIntensityFrac ?? Fraction.Of(0.18));

    private void Collect(List<DynamicWaterTurbulenceEmitter> output,Meter x,Meter z,Meter? radius,int limit,Fraction minimum)
    {
        output.Clear();
        foreach (var b in View.Values)
        foreach (var point in b.Spray)
        {
            if (output.Count >= limit) return;
            if (point.TurbulenceFrac >= minimum &&
                (radius == null || Distance(point.XMeters-x,point.ZMeters-z) <= radius.Value)) output.Add(point);
        }
    }

    /// <summary>
    /// Read-only display cells in row-major order with a one-control halo. Each axis
    /// has VisualCellsSide entries centered (index âˆ’ 0.5) Ã— 0.5 m from the block origin.
    /// Use TrySampleDynamic for point contacts.
    /// </summary>
    public bool TryGetBlockVisualCells(int bx,int bz,out ReadOnlyMemory<WaterVisualCell> cells)
        => TryGetBlockVisualData(bx,bz,out cells,out _,out _);

    /// <summary>Read one publication, including the point-grid halo that registers the render bed.</summary>
    public bool TryGetBlockVisualData(int bx,int bz,out ReadOnlyMemory<WaterVisualCell> cells,
        out ReadOnlyMemory<DynamicWaterSample> points,out ReadOnlyMemory<Meter> iceMeters)
    {
        if (View.TryGetValue((bx,bz),out var block) && block.Controls is { } data)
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

    public bool FillBlockVisualGrid65(int bx,int bz,Meter[] outSurfaceY,Meter[] outDepth,SpeedMps[] outVelX,
        SpeedMps[] outVelZ,FroudeNumber[] outFroude,Fraction[] outTurb,Meter[]? outIceThicknessMeters = null,bool includeHalo = false)
    {
        if (!View.TryGetValue((bx,bz),out var block)) return false;
        int n = includeHalo ? Side : Side-2;
        for (int j = 0; j < n; j++)
        for (int i = 0; i < n; i++)
        {
            int dst = j*n+i, src = j*Side+i + (includeHalo ? 0 : Side+1);
            var point = block.Grid[src];
            outSurfaceY[dst] = point.WaterSurfaceMeters;
            outDepth[dst] = point.WaterDepthMeters;
            outVelX[dst] = point.VelXMps;
            outVelZ[dst] = point.VelZMps;
            outFroude[dst] = point.FroudeNumber;
            outTurb[dst] = point.TurbulenceFrac;
            if (outIceThicknessMeters != null) outIceThicknessMeters[dst] = block.IceMeters[src];
        }
        return true;
    }

    public bool TrySampleSurfaceState(Meter xMeters,Meter zMeters,out DynamicWaterSurfaceSample sample)
    {
        sample = default;
        var water = _terrain.Unified2mHydrology;
        if (water == null || !water.TrySampleAt(xMeters,zMeters,out var swe,out var saturation,out _,out _,out _,out _))
            return false;
        Meter delta = SampleBedDeltaMeters(xMeters,zMeters);
        if (water is IMobileBedSource bed && bed.TrySampleBedDeltaMeters(xMeters,zMeters,out var dz)) delta += dz;
        Meter depth = Meter.Zero;
        if (swe > Meter.Zero)
        {
            var weather = _terrain.Weather;
            var t = weather.SampleAirTempC(_terrain.ElevationAt(xMeters,zMeters)+_terrain.ValleyDatumAslMeters);
            depth = swe;
            for (int i = 0; i < 2; i++)
                depth = swe*(Fraction.Of(1000)/weather.ComputeSnowBulkDensityKgPerM3(depth,weather.DayOfYear,t));
        }
        sample = new DynamicWaterSurfaceSample(depth,saturation,
            Meter.Max(Meter.Zero,delta));
        return true;
    }

    public bool FillBlockSurfaceStateArrays(int bx,int bz,Meter[] snowDepthMeters,
        Fraction[] subsurfaceWetnessFrac,Meter[] depositMeters)
    {
        if (!View.ContainsKey((bx,bz))) return false;
        for (int j = 0; j < BlockCells; j++)
        for (int i = 0; i < BlockCells; i++)
        {
            int k = j*BlockCells+i;
            TrySampleSurfaceState(Origin(bx)+Center(i),Origin(bz)+Center(j),out var sample);
            snowDepthMeters[k] = sample.SnowDepthMeters;
            subsurfaceWetnessFrac[k] = sample.SubsurfaceWetnessFrac;
            depositMeters[k] = sample.DepositMeters;
        }
        return true;
    }
}
