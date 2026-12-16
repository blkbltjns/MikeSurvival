using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

[Flags]
public enum RockTransport { Residual = 0, Quarrying = 1, Rockfall = 2, Bedload = 16 }

/// <summary>Local realization of two steep joint sets and a cross joint. A given
/// world-space structural panel always intersects the same three joint families.</summary>
public readonly struct JointBlock
{
    public Meter LengthMeters { get; }
    public Meter WidthMeters { get; }
    public Meter ThicknessMeters { get; }
    public AngleRad StrikeRad { get; }
    public VolumeM3 Volume => AreaM2.FromRect(LengthMeters, WidthMeters) * ThicknessMeters;

    private JointBlock(Meter length, Meter width, Meter thickness, AngleRad strike)
    {
        LengthMeters = length;
        WidthMeters = width;
        ThicknessMeters = thickness;
        StrikeRad = strike;
    }

    internal static long Key(int seed, long x, long z, int family)
    {
        // XOR of two odd products is invariant under simultaneous negation.
        // Mix X before combining it with Z to distinguish opposite source sites.
        unchecked
        {
            ulong xKey = ModelMath.SplitMix64((ulong)x * 0x9E3779B97F4A7C15UL);
            return (long)ModelMath.SplitMix64((ulong)seed ^ xKey
                ^ ((ulong)z * 0xBF58476D1CE4E5B9UL) ^ ((ulong)family * 0x94D049BB133111EBUL));
        }
    }

    internal static Fraction Draw(long key) =>
        (Fraction.Of(unchecked((ulong)key) >> 12) + Fraction.Of(0.5)) / Fraction.Of(4503599627370496.0);

    // [D] Independent Poisson-distributed joints along strike-normal transects.
    // Exponential gaps have mean spacing 1 / linear fracture intensity.
    public static readonly Meter PanelMeters = Meter.Create(6);
    public static AngleRad RegionalStrike(int seed) =>
        AngleRad.Radians(Draw(Key(seed, 0, 0, 1)) * Fraction.Of(Math.PI));

    private static readonly Meter MeanJointIntervalMeters = Meter.Create(1.8);

    private static Meter NextJointMeters(int seed, long x, long z, int family) =>
        MeanJointIntervalMeters * -Draw(Key(seed,x,z,family)).Log();

    // At a point inside the rock both sides contribute to the containing gap.
    // The GPU detachment survey uses these same world-indexed transects.
    public static Meter TransectGapMeters(int seed, long index, bool alongU) =>
        alongU ? NextJointMeters(seed,index,0,2) + NextJointMeters(seed,index,0,5)
               : NextJointMeters(seed,0,index,3) + NextJointMeters(seed,0,index,6);

    // Retreat into an open ice wall is a one-sided distance to the next joint.
    internal static Meter IceWallRetreatMeters(int seed, Meter x, Meter z)
    {
        var (ix,iz) = PanelAt(seed,x,z);
        return Meter.Min(NextJointMeters(seed,ix,0,2), NextJointMeters(seed,0,iz,3));
    }

    private static (long,long) PanelAt(int seed,Meter x,Meter z)
    {
        AngleRad strike = RegionalStrike(seed);
        Meter u = x * strike.Cos() + z * strike.Sin();
        Meter v = z * strike.Cos() - x * strike.Sin();
        return ((u / PanelMeters).FloorToLong(), (v / PanelMeters).FloorToLong());
    }

    public static JointBlock At(int seed, Meter x, Meter z, Fraction weakness)
    {
        AngleRad strike = RegionalStrike(seed);
        var (ix,iz) = PanelAt(seed,x,z);
        Fraction intensity = Fraction.One + weakness * Fraction.Of(4);
        Meter a = TransectGapMeters(seed, ix, true) / intensity;
        Meter b = TransectGapMeters(seed, iz, false) / intensity;
        Meter c = (NextJointMeters(seed,ix,iz,4) + NextJointMeters(seed,ix,iz,7)) / intensity;
        return new JointBlock(Meter.Max(a, b), Meter.Min(a, b), c,
            a >= b ? strike : AngleRad.Radians(strike.Radians() + Fraction.Of(Math.PI / 2)));
    }
}

internal readonly struct IceQuarry
{
    internal readonly bool Present;
    internal readonly VolumeM3 Cut;
    internal readonly long ReceiverX, ReceiverZ;
    internal IceQuarry(VolumeM3 cut, long x, long z) => (Present, Cut, ReceiverX, ReceiverZ) = (true, cut, x, z);
}

public readonly struct RockDeposit
{
    public GeologyBuriedBoulder Block { get; }
    public RockTransport History { get; }
    public Meter SourceXMeters { get; }
    public Meter SourceZMeters { get; }
    public Meter TravelMeters { get; }
    public JointBlock Parent { get; }
    public VolumeM3 SolidVolume { get; }
    public int ReleaseStep { get; }
    public MassKg Mass => MassKg.Kg(SolidVolume.CubicMeters() * DensityKgPerM3.KgPerM3(2650).KgPerM3());

    internal RockDeposit(GeologyBuriedBoulder block, RockTransport history, Meter x, Meter z,
        Meter travel, JointBlock parent, VolumeM3 volume, int releaseStep)
    {
        Block = block;
        History = history;
        SourceXMeters = x;
        SourceZMeters = z;
        TravelMeters = travel;
        Parent = parent;
        SolidVolume = volume;
        ReleaseStep = releaseStep;
    }
}

/// <summary>Tagged solid volume within the continuum. No void volume, water or additional bed change.</summary>
public sealed class RockInventory
{
    internal readonly Dictionary<(long, long), IReadOnlyList<RockDeposit>> Cells = new();
    private readonly Dictionary<(long, long), VolumeM3> _matrix = new();
    internal readonly VolumeM3[] Broken = new VolumeM3[StageBPhysicsConstants.ErosionSteps];
    public IReadOnlyList<VolumeM3> PanelReleaseVolumesM3 => Broken;
    internal readonly VolumeM3[] RiverExports = new VolumeM3[StageBPhysicsConstants.ErosionSteps];
    public IReadOnlyList<VolumeM3> BoulderExportVolumesM3 => RiverExports;
    public VolumeM3 Quarried { get; internal set; }
    public VolumeM3 Released { get; internal set; }
    public VolumeM3 Matrix { get; private set; }
    public VolumeM3 IceExported { get; internal set; }
    public VolumeM3 Exported { get; internal set; }
    public VolumeM3 Deposited { get; internal set; }
    public long BouldersReleased { get; internal set; }
    public long BouldersExported { get; internal set; }
    public VolumeM3 MatrixInL3(long x, long z) =>
        _matrix.TryGetValue((x, z), out var volume) ? volume : VolumeM3.Zero;
    internal void AddMatrix(long x, long z, VolumeM3 volume)
    {
        if (volume.CubicMeters() <= Fraction.Zero) return;
        _matrix[(x, z)] = MatrixInL3(x, z) + volume;
        Matrix += volume;
    }
    public IReadOnlyList<RockDeposit> At(long x, long z) =>
        Cells.TryGetValue((x, z), out var rocks) ? rocks : Array.Empty<RockDeposit>();
}

/// <summary>Consumes each Vulkan interval as soon as its hydraulics are known.
/// Dense bed snapshots and receiver maps are never retained between steps.</summary>
public sealed class RockHistory
{
    public readonly struct Panel
    {
        internal readonly int Cell;
        internal readonly Meter BrokenMeters;
        internal readonly Fraction Weakness;
        public Panel(int cell, Meter brokenMeters, Fraction weakness)
            => (Cell, BrokenMeters, Weakness) = (cell, brokenMeters, weakness);
    }

    public readonly struct Edge
    {
        internal readonly int Receiver;
        internal readonly Meter ShearHeadMeters;
        public Edge(int receiver, Meter shearHeadMeters) => (Receiver, ShearHeadMeters) = (receiver, shearHeadMeters);
    }

    private sealed class Particle
    {
        internal int Cell;
        internal int Multiplicity = 1;
        internal long SourceKey;
        internal VolumeM3 TotalVolume => Volume * Fraction.Of(Multiplicity);
        internal readonly long Id;
        internal readonly int Step;
        internal readonly JointBlock Parent;
        internal readonly VolumeM3 Volume;
        internal readonly Meter SourceX, SourceZ, OffsetX, OffsetZ, Radius, Height, Threshold;
        internal RockTransport Mode;
        internal Meter Travel, Support;

        internal Particle(int cell, long id, int step, JointBlock parent, VolumeM3 volume, Meter sourceX,
            Meter sourceZ, Meter offsetX, Meter offsetZ, RockTransport mode, Meter travel, Meter support)
        {
            (Cell, Id, Step, Parent, Volume) = (cell, id, step, parent, volume);
            (SourceX, SourceZ, OffsetX, OffsetZ) = (sourceX, sourceZ, offsetX, offsetZ);
            (Mode, Travel, Support) = (mode, travel, support);
            var scale = (volume / (parent.Volume * Inscribed)).Pow(Third);
            Height = Meter.Min(parent.WidthMeters, parent.ThicknessMeters) * scale;
            var area = (volume / Height) / Inscribed;
            Radius = Meter.Create(1) * (area / AreaM2.SquareMeters(1)).Sqrt() * Half;
            Threshold = MinimumShearHeadMeters * (volume / MinimumVolume).Pow(Third);
        }

    }

    // Keep the selected footprint and provenance. A request for a page
    // materializes its deposits without retaining the domain or the solver.
    private readonly struct Footprint
    {
        private readonly Particle _path;
        private readonly long _id;
        private readonly Meter _x, _z, _base, _burial, _sx, _sz;
        internal Footprint(Particle path,long id,Meter x,Meter z,Meter bed,Meter burial,Meter sx,Meter sz)
            => (_path,_id,_x,_z,_base,_burial,_sx,_sz) = (path,id,x,z,bed-burial,burial,sx,sz);

        internal RockDeposit Deposit => new(
            new GeologyBuriedBoulder(_id,_x,_z,_base,_path.Radius,_path.Height,_burial),
            _path.Mode,_sx,_sz,_path.Travel,_path.Parent,_path.Volume,_path.Step);
    }

    private sealed class DepositPage : IReadOnlyList<RockDeposit>
    {
        private readonly List<Footprint> _selected = new();
        public void Add(Footprint p) => _selected.Add(p);
        public int Count => _selected.Count;
        public RockDeposit this[int i] => _selected[i].Deposit;
        public IEnumerator<RockDeposit> GetEnumerator()
        {
            foreach (var p in _selected) yield return p.Deposit;
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static readonly Fraction Half = Fraction.Of(0.5);
    private static readonly Fraction Third = Fraction.One / Fraction.Of(3);
    private static readonly Fraction Inscribed = Fraction.Of(Math.PI / 6);
    private static readonly Meter BoulderDiameter = Meter.Create(0.256);
    private static readonly VolumeM3 MinimumVolume = AreaM2.FromRect(BoulderDiameter, BoulderDiameter) * BoulderDiameter * Inscribed;
    public static readonly Meter MinimumShearHeadMeters = BoulderDiameter *
        StageBPhysicsConstants.SedimentSpecificGravityMinusOneFrac * StageBPhysicsConstants.CriticalShieldsTauStarFrac;

    private readonly StageBSubBasinInput _input;
    private readonly UnifiedSubBasinDescriptor _basin;
    private readonly Func<int,bool> _owned;
    private readonly int _width, _seed;
    private readonly HashSet<int> _outletParents = new();
    private readonly Meter _dx, _diagonal;
    private readonly RockInventory _inventory = new();
    private readonly List<Particle> _particles = new();
    private int _next;

    public RockHistory(StageBSubBasinInput input, Func<int,bool> isOwned)
    {
        _input = input;
        _basin = input.Basin;
        _seed = input.Geology.Seed;
        _owned = isOwned;
        _width = _basin.GridWidth;
        _dx = _basin.CellSizeMeters;
        _diagonal = _dx * Fraction.Of(2).Sqrt();
        foreach (var face in _basin.OutletFaces) _outletParents.Add(face.LogicalCell);
    }

    private Meter X(int i) => _basin.CellCenterWorldXMeters(i % _width);
    private Meter Z(int i) => _basin.CellCenterWorldZMeters(i / _width);
    private Meter Length(int i, int j) => i / _width == j / _width || i % _width == j % _width ? _dx : _diagonal;
    private static Meter Distance(Meter x, Meter z) =>
        Meter.Create(1) * (x.Meters() * x.Meters() + z.Meters() * z.Meters()).Sqrt();

    private (long, long) Tile(int i)
    {
        const int side = UnifiedWatershedConstants.Cells2mPerL3;
        return (_basin.OriginL3Ix + (i%_width)/side, _basin.OriginL3Iz + (i/_width)/side);
    }

    private void Matrix(int i, VolumeM3 volume)
    {
        var (x, z) = Tile(i);
        _inventory.AddMatrix(x, z, volume);
    }

    // Enumerate full joint prisms and the final partial one. No iteration over
    // unresolved fines, even if the joint family is exceptionally closely spaced.
    private void Release(int source, int target, int step, JointBlock fabric, VolumeM3 supply, Meter travel,
        Func<int, Meter> bed)
    {
        bool ice = step < 0;
        VolumeM3 prism = fabric.Volume;
        if (prism * Inscribed < MinimumVolume)
        {
            Matrix(target, supply);
            return;
        }
        long key = JointBlock.Key(_seed, (X(source)/_dx).FloorToLong(), (Z(source)/_dx).FloorToLong(), step);
        VolumeM3 remaining = supply, tagged = VolumeM3.Zero;
        for (long ordinal = 0; remaining * Inscribed >= MinimumVolume; ordinal++)
        {
            VolumeM3 piece = prism.CubicMeters() < remaining.CubicMeters() ? prism : remaining;
            VolumeM3 solid = piece * Inscribed;
            remaining -= piece;
            long id = JointBlock.Key(_seed, key, ordinal, 0) | long.MinValue;
            Meter Offset(int axis) => (ice ? WorldGrid.L3Meters : _dx) *
                (JointBlock.Draw(JointBlock.Key(_seed, id, ordinal, axis)) - Half);
            Meter ox = Offset(1), oz = Offset(2);
            Meter sx = X(source) + ox, sz = Z(source) + oz;
            int cell = target;
            if (ice)
            {
                if (!_basin.TryWorldToCell(X(target)+ox, Z(target)+oz, out int x, out int z) || !_owned(z*_width+x))
                    throw new InvalidOperationException("Ice ablation footprint escaped its owned tile.");
                cell = z*_width+x;
                ox = X(target)+ox-X(cell);
                oz = Z(target)+oz-Z(cell);
            }
            var path = new Particle(cell, id, step, fabric, solid, sx, sz, ox, oz,
                ice ? RockTransport.Quarrying : RockTransport.Residual, travel, bed(cell));
            if (!ice && ordinal == 0 && remaining.CubicMeters() >= prism.CubicMeters())
            {
                // Full prisms have identical size, initial support and trajectory.
                // Subtract prisms in release order so the final residual is unchanged.
                path.SourceKey = key;
                while (remaining.CubicMeters() >= prism.CubicMeters())
                {
                    remaining -= prism;
                    ++path.Multiplicity;
                    ++ordinal;
                }
            }
            _particles.Add(path);
            _inventory.BouldersReleased += path.Multiplicity;
            tagged += path.TotalVolume;
        }
        Matrix(target, supply - tagged);
    }

    private void Ablate(Func<int, Meter> bed)
    {
        const int side = UnifiedWatershedConstants.Cells2mPerL3;
        int Center(long x, long z)
        {
            long col = (x - _basin.OriginL3Ix) * side + side / 2;
            long row = (z - _basin.OriginL3Iz) * side + side / 2;
            if ((ulong)col >= (ulong)_width || (ulong)row >= (ulong)_basin.GridHeight) return -1;
            int i = (int)row * _width + (int)col;
            return _owned(i) ? i : -1;
        }

        var demand = new Dictionary<int, AreaM2>();
        var supply = new List<(int source, int target, Meter travel, VolumeM3 volume, JointBlock block)>();
        var seen = new HashSet<int>();
        foreach (var (x, z) in _basin.InteriorL3Cells)
        {
            if (!_input.Voronoi.TryIceHistory(x, z, out var ice) || ice.Cut <= VolumeM3.Zero) continue;
            int source = Center(x, z), current = source;
            if (source < 0) throw new InvalidOperationException("Ice source outside its owning basin.");
            _inventory.Quarried += ice.Cut;
            var path = ice;
            Meter travel = Meter.Zero;
            seen.Clear();
            seen.Add(source);
            while (true)
            {
                int j = Center(path.ReceiverX, path.ReceiverZ);
                if (j < 0) { current = -1; break; }
                if (!seen.Add(j)) break;
                travel += Distance(X(current)-X(j), Z(current)-Z(j));
                current = j;
                if (!_input.Voronoi.TryIceHistory(path.ReceiverX, path.ReceiverZ, out path)) break;
            }
            if (current < 0)
            {
                _inventory.IceExported += ice.Cut;
                continue;
            }
            // Stage A uses the regional unweakened joint families on glacial walls.
            var fabric = JointBlock.At(_seed, X(source), Z(source), Fraction.Zero);
            demand.TryGetValue(current, out var area);
            demand[current] = area + ice.Cut / fabric.ThicknessMeters;
            supply.Add((source, current, travel, ice.Cut, fabric));
        }
        _inventory.Released += _inventory.Quarried;
        _inventory.Exported += _inventory.IceExported;
        foreach (var p in supply)
        {
            var accessible = p.volume * Fraction.Min(Fraction.One, WorldGrid.L3AreaM2 / demand[p.target]);
            Matrix(p.target, p.volume - accessible);
            Release(p.source, p.target, -1, p.block, accessible, p.travel, bed);
        }
    }

    private (int Cell, Meter Distance) Runout(int i, Func<int, Meter> bed)
    {
        Meter head = Meter.Zero, distance = Meter.Zero;
        while (true)
        {
            int steepest = -1;
            Meter level = bed(i);
            Fraction grade = Fraction.Zero;
            for (int z = -1; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
            {
                int j = i + z*_width+x;
                if (j == i || (uint)j >= _basin.TotalGridCellCount || (uint)(i%_width+x) >= (uint)_width || !_owned(j)) continue;
                if (x != 0 && z != 0)
                {
                    int u = i+x, v = i+z*_width;
                    if ((!_owned(u) || bed(u)>level) && (!_owned(v) || bed(v)>level)) continue;
                }
                var slope = (level-bed(j)) / Length(i,j);
                if (slope <= grade) continue;
                steepest = j;
                grade = slope;
            }
            if (steepest < 0) return (i,distance);
            Meter length = Length(i,steepest);
            head += length * (grade - StageBPhysicsConstants.HillsideReposeSlopeTanFrac);
            if (head <= Meter.Zero) return (i,distance);
            distance += length;
            i = steepest;
        }
    }

    public void Advance(int step, Panel[] sources, IReadOnlyDictionary<int, Edge> competent, Func<int, Meter> bed)
    {
        if (step != _next)
            throw new InvalidOperationException("Expected consecutive full geological intervals.");
        _next++;
        if (step == 0) Ablate(bed);
        Array.Sort(sources, (a,b) => a.Cell.CompareTo(b.Cell));
        foreach (var source in sources)
        {
            int i = source.Cell;
            // A refined column may contribute a sub-micrometre parent mean.
            // Geometric equality rounds to micrometres. Source mass uses the exact value.
            if (!_owned(i) || source.BrokenMeters.Meters() <= Fraction.Zero)
                throw new InvalidOperationException($"Invalid panel release at step {step}, cell {i}, thickness {source.BrokenMeters}.");
            var volume = StageBPhysicsConstants.CellAreaM2 * source.BrokenMeters;
            _inventory.Broken[step] += volume;
            Release(i, i, step, JointBlock.At(_seed, X(i), Z(i), source.Weakness), volume, Meter.Zero, bed);
        }
        _inventory.Released += _inventory.Broken[step];

        if (_particles.Count == 0) return;
        // Complete lazy transfer from Vulkan on the owning thread before any
        // worker reads this interval's immutable surface.
        _ = bed(_particles[0].Cell);
        const int batch = 8192;
        Parallel.For(0, (_particles.Count+batch-1)/batch, part =>
        {
            var paths = new Dictionary<int,(int Cell,Meter Distance)>();
            int end = Math.Min((part+1)*batch,_particles.Count);
            for (int k = part*batch; k < end; k++)
            {
                var p = _particles[k];
                if (bed(p.Cell) > p.Support) continue;
                if (!paths.TryGetValue(p.Cell,out var path))
                    paths.Add(p.Cell,path=Runout(p.Cell,bed));
                if (path.Cell != p.Cell)
                {
                    p.Mode |= RockTransport.Rockfall;
                    p.Travel += path.Distance;
                    p.Cell = path.Cell;
                }
                while (competent.TryGetValue(p.Cell, out var edge) && edge.ShearHeadMeters > p.Threshold)
                {
                    p.Mode |= RockTransport.Bedload;
                    if (edge.Receiver == -1 && _outletParents.Contains(p.Cell))
                    {
                        p.Cell = -1;
                        break;
                    }
                    int j = edge.Receiver;
                    if ((uint)j >= _basin.TotalGridCellCount || !_owned(j) || j == p.Cell)
                        throw new InvalidOperationException("Missing receiver of a mobile boulder.");
                    p.Travel += Length(p.Cell,j);
                    p.Cell = j;
                }
                if (p.Cell >= 0) p.Support = bed(p.Cell);
            }
        });
        int retained = 0;
        for (int k = 0; k < _particles.Count; k++)
        {
            var p = _particles[k];
            if (p.Cell < 0)
            {
                _inventory.RiverExports[step] += p.TotalVolume;
                _inventory.Exported += p.TotalVolume;
                _inventory.BouldersExported += p.Multiplicity;
                continue;
            }
            _particles[retained++] = p;
        }
        _particles.RemoveRange(retained, _particles.Count - retained);
    }

    public RockInventory Finish(Func<int,Meter> surfaceLocalMeters)
    {
        if (_next != StageBPhysicsConstants.ErosionSteps)
            throw new InvalidOperationException("Cannot publish an incomplete geological particle history.");
        var bed = surfaceLocalMeters;
        var occupied = new Dictionary<int, List<GeologyBuriedBoulder>>();
        var deposits = new Dictionary<(long, long), DepositPage>();
        Meter largest = Meter.Zero;

        Meter SupportAt(Particle p,Meter offsetX,Meter offsetZ)
        {
            int i = p.Cell;
            int sx = offsetX < Meter.Zero ? -1 : 1, sz = offsetZ < Meter.Zero ? -1 : 1;
            Fraction u = (offsetX / _dx).Abs(), v = (offsetZ / _dx).Abs();
            Meter Sample(int x, int z)
            {
                int j = i + x + z*_width;
                return (uint)(i%_width+x)<(uint)_width && (uint)j<_basin.TotalGridCellCount && _owned(j) ? bed(j) : bed(i);
            }
            Meter a = bed(i) + (Sample(sx,0) - bed(i))*u;
            Meter b = Sample(0,sz) + (Sample(sx,sz)-Sample(0,sz))*u;
            return a + (b-a)*v;
        }

        bool Overlap(int i, Meter x, Meter z, Meter radius)
        {
            int reach = 1 + ((radius + largest) / _dx).FloorToInt();
            for (int row = Math.Max(0,i/_width-reach); row <= Math.Min(_basin.GridHeight-1,i/_width+reach); row++)
            for (int col = Math.Max(0,i%_width-reach); col <= Math.Min(_width-1,i%_width+reach); col++)
            {
                if (!occupied.TryGetValue(row*_width+col, out var neighbors)) continue;
                foreach (var b in neighbors)
                {
                    Fraction r = (radius+b.RadiusMeters)/_dx;
                    Fraction u = (x-b.XMeters)/_dx, v = (z-b.ZMeters)/_dx;
                    if (u*u + v*v < r*r) return true;
                }
            }
            return false;
        }

        // Uppermost exposed top wins a shared footprint. The source ID is the
        // deterministic tie breaker, independent of dispatch and paging order.
        foreach (Particle p in _particles)
            p.Support = p.Height - Meter.Max(Meter.Zero, bed(p.Cell) - p.Support);
        _particles.Sort((a,b) => {
            Meter ar = a.Support, br = b.Support;
            return ar > br ? -1 : br > ar ? 1 : a.Id.CompareTo(b.Id);
        });
        var ties = new List<(long Id,int Index,int Ordinal)>();
        for (int first = 0; first < _particles.Count;)
        {
            Meter top = _particles[first].Support;
            int end = first;
            ties.Clear();
            while (end < _particles.Count && _particles[end].Support == top)
            {
                var p = _particles[end];
                if (p.Height-p.Support >= p.Height)
                    Matrix(p.Cell,p.TotalVolume);
                else
                {
                    ties.Add((p.Id,end,0));
                    for (int j=1; j<p.Multiplicity; ++j)
                        ties.Add((JointBlock.Key(_seed,p.SourceKey,j,0) | long.MinValue,end,j));
                }
                ++end;
            }
            first = end;
            if (ties.Count > 1) ties.Sort((a,b) => a.Id.CompareTo(b.Id));
            foreach (var (id,index,ordinal) in ties)
            {
                var p = _particles[index];
                int i = p.Cell;
                Meter Offset(int axis) => _dx * (JointBlock.Draw(JointBlock.Key(_seed,id,ordinal,axis)) - Half);
                Meter ox = ordinal == 0 ? p.OffsetX : Offset(1);
                Meter oz = ordinal == 0 ? p.OffsetZ : Offset(2);
                Meter x = X(i)+ox, z = Z(i)+oz;
                if (Overlap(i,x,z,p.Radius))
                {
                    Matrix(i,p.Volume);
                    continue;
                }
                Meter sx = ordinal == 0 ? p.SourceX : p.SourceX-p.OffsetX+ox;
                Meter sz = ordinal == 0 ? p.SourceZ : p.SourceZ-p.OffsetZ+oz;
                var footprint = new Footprint(p,id,x,z,SupportAt(p,ox,oz),p.Height-p.Support,sx,sz);
                var tile = Tile(i);
                if (!deposits.TryGetValue(tile, out var cell)) deposits[tile] = cell = new();
                cell.Add(footprint);
                if (!occupied.TryGetValue(i, out var bucket)) occupied[i] = bucket = new();
                bucket.Add(footprint.Deposit.Block);
                largest = Meter.Max(largest,p.Radius);
                _inventory.Deposited += p.Volume;
            }
        }
        foreach (var pair in deposits) _inventory.Cells.Add(pair.Key,pair.Value);
        _particles.Clear();
        return _inventory;
    }
}
