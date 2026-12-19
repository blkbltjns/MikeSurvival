using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

[Flags]
public enum RockTransport { Residual = 0, Quarrying = 1, Rockfall = 2, Bedload = 4 }

/// <summary>Local realization of two steep joint sets and a cross joint. A given
/// world-space structural panel always intersects the same three joint families.</summary>
public readonly struct JointBlock
{
    public Meter LengthMeters { get; }
    public Meter WidthMeters { get; }
    public Meter ThicknessMeters { get; }
    public AngleRad StrikeRad { get; }
    public VolumeM3 VolumeM3 => AreaM2.FromRect(LengthMeters, WidthMeters) * ThicknessMeters;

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
        MeanJointIntervalMeters * -Draw(Key(seed, x, z, family)).Log();

    // At a point inside the rock both sides contribute to the containing gap.
    // The GPU detachment survey uses these same world-indexed transects.
    public static Meter TransectGapMeters(int seed, long index, bool alongU) =>
        alongU ? NextJointMeters(seed, index, 0, 2) + NextJointMeters(seed, index, 0, 5)
               : NextJointMeters(seed, 0, index, 3) + NextJointMeters(seed, 0, index, 6);

    // Retreat into an open ice wall is a one-sided distance to the next joint.
    internal static Meter IceWallRetreatMeters(int seed, Meter x, Meter z)
    {
        var (ix, iz) = PanelAt(seed, x, z);
        return Meter.Min(NextJointMeters(seed, ix, 0, 2), NextJointMeters(seed, 0, iz, 3));
    }

    private static (long, long) PanelAt(int seed, Meter x, Meter z)
    {
        AngleRad strike = RegionalStrike(seed);
        Meter u = x * strike.Cos() + z * strike.Sin();
        Meter v = z * strike.Cos() - x * strike.Sin();
        return ((u / PanelMeters).FloorToLong(), (v / PanelMeters).FloorToLong());
    }

    public static JointBlock At(int seed, Meter x, Meter z, Fraction weakness)
    {
        AngleRad strike = RegionalStrike(seed);
        var (ix, iz) = PanelAt(seed, x, z);
        Fraction intensity = Fraction.One + weakness * Fraction.Of(4);
        Meter a = TransectGapMeters(seed, ix, true) / intensity;
        Meter b = TransectGapMeters(seed, iz, false) / intensity;
        Meter c = (NextJointMeters(seed, ix, iz, 4) + NextJointMeters(seed, ix, iz, 7)) / intensity;
        return new JointBlock(Meter.Max(a, b), Meter.Min(a, b), c,
            a >= b ? strike : AngleRad.Radians(strike.Radians() + Fraction.Of(Math.PI / 2)));
    }
}

public readonly struct RockDeposit
{
    public GeologyBuriedBoulder Block { get; }
    public RockTransport History { get; }
    public Meter SourceXMeters { get; }
    public Meter SourceZMeters { get; }
    public Meter TravelMeters { get; }
    public JointBlock Parent { get; }
    public VolumeM3 SolidVolumeM3 { get; }
    public int ReleaseStep { get; }

    internal RockDeposit(
        GeologyBuriedBoulder block, RockTransport history, Meter x, Meter z,
        Meter travel, JointBlock parent, VolumeM3 volumeM3, int releaseStep)
    {
        Block = block;
        History = history;
        SourceXMeters = x;
        SourceZMeters = z;
        TravelMeters = travel;
        Parent = parent;
        SolidVolumeM3 = volumeM3;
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
    public VolumeM3 QuarriedVolumeM3 { get; internal set; }
    public VolumeM3 ReleasedVolumeM3 { get; internal set; }
    public VolumeM3 MatrixVolumeM3 { get; private set; }
    public VolumeM3 IceExportedVolumeM3 { get; internal set; }
    public VolumeM3 ExportedVolumeM3 { get; internal set; }
    public VolumeM3 DepositedVolumeM3 { get; internal set; }
    public long BouldersReleased { get; internal set; }
    public long BouldersExported { get; internal set; }
    public VolumeM3 MatrixInL3VolumeM3(long x, long z) =>
        _matrix.TryGetValue((x, z), out var volume) ? volume : VolumeM3.Zero;
    internal void AddMatrix(long x, long z, VolumeM3 volume)
    {
        if (volume.CubicMeters() <= Fraction.Zero) return;
        _matrix[(x, z)] = MatrixInL3VolumeM3(x, z) + volume;
        MatrixVolumeM3 += volume;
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
        internal VolumeM3 TotalVolumeM3 => VolumeM3 * Fraction.Of(Multiplicity);
        internal readonly long Id;
        internal readonly int Step;
        internal readonly JointBlock Parent;
        internal readonly VolumeM3 VolumeM3;
        internal readonly Meter SourceXMeters, SourceZMeters, OffsetXMeters, OffsetZMeters, RadiusMeters, HeightMeters, ThresholdMeters;
        internal RockTransport Mode;
        internal Meter TravelMeters, BaseBedElevMeters;

        internal Particle(
            int cell, long id, int step, JointBlock parent, VolumeM3 volumeM3,
            Meter sourceXMeters, Meter sourceZMeters, Meter offsetXMeters, Meter offsetZMeters,
            RockTransport mode, Meter travelMeters, Meter baseBedElevMeters)
        {
            (Cell, Id, Step, Parent, VolumeM3) = (cell, id, step, parent, volumeM3);
            (SourceXMeters, SourceZMeters, OffsetXMeters, OffsetZMeters) = (sourceXMeters, sourceZMeters, offsetXMeters, offsetZMeters);
            (Mode, TravelMeters, BaseBedElevMeters) = (mode, travelMeters, baseBedElevMeters);
            Fraction scale = (volumeM3 / (parent.VolumeM3 * Inscribed)).Pow(Third);
            HeightMeters = Meter.Min(parent.WidthMeters, parent.ThicknessMeters) * scale;
            AreaM2 area = (volumeM3 / HeightMeters) / Inscribed;
            RadiusMeters = area.Sqrt() * Half;
            ThresholdMeters = MinimumShearHeadMeters * (volumeM3 / MinimumVolumeM3).Pow(Third);
        }
    }

    // Keep the selected footprint and provenance. A request for a page
    // materializes its deposits without retaining the domain or the solver.
    private readonly struct Footprint
    {
        private readonly Particle _path;
        private readonly long _id;
        private readonly Meter _x, _z, _base, _burial, _sx, _sz;
        internal Footprint(Particle path, long id, Meter x, Meter z, Meter bed, Meter burial, Meter sx, Meter sz)
            => (_path, _id, _x, _z, _base, _burial, _sx, _sz) = (path, id, x, z, bed - burial, burial, sx, sz);

        internal RockDeposit Deposit => new(
            new GeologyBuriedBoulder(_id, _x, _z, _base, _path.RadiusMeters, _path.HeightMeters, _burial, isDeposit: true),
            _path.Mode, _sx, _sz, _path.TravelMeters, _path.Parent, _path.VolumeM3, _path.Step);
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
    private static readonly Meter BoulderDiameterMeters = Meter.Create(0.256);
    private static readonly Meter GlacialLodgementLengthMeters = Meter.Create(900.0);
    private static readonly VolumeM3 MinimumVolumeM3 =
        AreaM2.FromRect(BoulderDiameterMeters, BoulderDiameterMeters) * BoulderDiameterMeters * Inscribed;
    public static readonly Meter MinimumShearHeadMeters = BoulderDiameterMeters *
        StageBPhysicsConstants.SedimentSpecificGravityMinusOneFrac * StageBPhysicsConstants.CriticalShieldsTauStarFrac;

    private readonly StageBSubBasinInput _input;
    private readonly UnifiedSubBasinDescriptor _basin;
    private readonly Func<int, bool> _owned;
    private readonly int _width, _seed;
    private readonly HashSet<int> _outletParents = new();
    private readonly Meter _dx, _diagonal;
    private readonly RockInventory _inventory = new();
    private readonly List<Particle> _particles = new();
    private int _next;

    public RockHistory(StageBSubBasinInput input, Func<int, bool> isOwned)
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
    private static Meter Distance(Meter x, Meter z) => Meter.Hypot(x, z);

    private (long, long) Tile(int i)
    {
        const int side = WorldGrid.L0PerL3Axis;
        return (_basin.OriginL3Ix + (i % _width) / side, _basin.OriginL3Iz + (i / _width) / side);
    }

    private void Matrix(int i, VolumeM3 volume)
    {
        var (x, z) = Tile(i);
        _inventory.AddMatrix(x, z, volume);
    }

    // Enumerate full joint prisms and the final partial one. No iteration over
    // unresolved fines, even if the joint family is exceptionally closely spaced.
    private void Release(
        int source, int target, int step, JointBlock fabric, VolumeM3 supply, Meter travel,
        Func<int, Meter> bed)
    {
        bool ice = step < 0;
        VolumeM3 prism = fabric.VolumeM3;
        if (prism * Inscribed < MinimumVolumeM3)
        {
            Matrix(target, supply);
            return;
        }
        const int side = WorldGrid.L0PerL3Axis;
        Fraction sideFrac = Fraction.Of(side);
        int tileBaseCol = ((target % _width) / side) * side;
        int tileBaseRow = ((target / _width) / side) * side;
        long key = JointBlock.Key(_seed, (X(source) / _dx).FloorToLong(), (Z(source) / _dx).FloorToLong(), step);
        if (ice)
        {
            long targetKey = JointBlock.Key(_seed, (X(target) / _dx).FloorToLong(), (Z(target) / _dx).FloorToLong(), -2);
            key = JointBlock.Key(_seed, key, targetKey, -3);
        }
        VolumeM3 remaining = supply, tagged = VolumeM3.Zero;
        for (long ordinal = 0; remaining * Inscribed >= MinimumVolumeM3; ordinal++)
        {
            VolumeM3 piece = prism.CubicMeters() < remaining.CubicMeters() ? prism : remaining;
            VolumeM3 solid = piece * Inscribed;
            remaining -= piece;
            long id = JointBlock.Key(_seed, key, ordinal, 0) | long.MinValue;
            Fraction drawX = JointBlock.Draw(JointBlock.Key(_seed, id, ordinal, 1));
            Fraction drawZ = JointBlock.Draw(JointBlock.Key(_seed, id, ordinal, 2));

            Meter ox, oz, sx, sz;
            int cell = target;
            if (ice)
            {
                // Derive the local 2 m cell directly from unit-interval draws so large world coordinates
                // cannot drift across the tile boundary through float/world round-trips.
                Fraction scaledX = drawX * sideFrac;
                Fraction scaledZ = drawZ * sideFrac;
                int lx = Math.Min(side - 1, scaledX.FloorToInt());
                int lz = Math.Min(side - 1, scaledZ.FloorToInt());
                cell = (tileBaseRow + lz) * _width + (tileBaseCol + lx);
                if (!_owned(cell))
                    throw new InvalidOperationException("Ice ablation footprint escaped its owned tile.");
                ox = _dx * (scaledX - Fraction.Of(lx) - Half);
                oz = _dx * (scaledZ - Fraction.Of(lz) - Half);
                sx = X(source) + WorldGrid.L3Meters * (drawX - Half);
                sz = Z(source) + WorldGrid.L3Meters * (drawZ - Half);
            }
            else
            {
                ox = _dx * (drawX - Half);
                oz = _dx * (drawZ - Half);
                sx = X(source) + ox;
                sz = Z(source) + oz;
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
            tagged += path.TotalVolumeM3;
        }
        Matrix(target, supply - tagged);
    }

    private void Ablate(Func<int, Meter> bed)
    {
        const int side = WorldGrid.L0PerL3Axis;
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
        var hops = new List<(int cell, Meter stepLen, Meter travel)>();

        void AddSlice(int sourceCell, int targetCell, Meter sliceTravel, VolumeM3 sliceVolume, JointBlock block)
        {
            if (sliceVolume.CubicMeters() <= Fraction.Zero)
                return;
            demand.TryGetValue(targetCell, out var area);
            demand[targetCell] = area + sliceVolume / block.ThicknessMeters;
            supply.Add((sourceCell, targetCell, sliceTravel, sliceVolume, block));
        }

        foreach (var (x, z) in _basin.InteriorL3Cells)
        {
            if (!_input.Voronoi.TryIceHistory(x, z, out var ice) || ice.CutVolumeM3 <= VolumeM3.Zero) continue;
            int source = Center(x, z), current = source;
            if (source < 0) throw new InvalidOperationException("Ice source outside its owning basin.");
            _inventory.QuarriedVolumeM3 += ice.CutVolumeM3;
            var path = ice;
            Meter travel = Meter.Zero;
            seen.Clear();
            seen.Add(source);
            hops.Clear();
            bool exported = false;
            while (true)
            {
                int j = Center(path.ReceiverX, path.ReceiverZ);
                if (j < 0) { exported = true; break; }
                if (!seen.Add(j)) break;
                Meter stepLen = Distance(X(current) - X(j), Z(current) - Z(j));
                travel += stepLen;
                current = j;
                hops.Add((current, stepLen, travel));
                if (!_input.Voronoi.TryIceHistory(path.ReceiverX, path.ReceiverZ, out path)) break;
            }

            // Stage A uses the regional unweakened joint families on glacial walls.
            var fabric = JointBlock.At(_seed, X(source), Z(source), Fraction.Zero);
            VolumeM3 remaining = ice.CutVolumeM3;
            if (exported)
            {
                for (int h = 0; h < hops.Count; h++)
                {
                    var (cell, stepLen, hopTravel) = hops[h];
                    Fraction lodgeFrac = Fraction.One - (-(stepLen / GlacialLodgementLengthMeters)).Exp();
                    VolumeM3 lodged = remaining * lodgeFrac;
                    if (lodged.CubicMeters() > Fraction.Zero)
                    {
                        remaining -= lodged;
                        AddSlice(source, cell, hopTravel, lodged, fabric);
                    }
                }
                _inventory.IceExportedVolumeM3 += remaining;
            }
            else if (hops.Count == 0)
            {
                AddSlice(source, source, Meter.Zero, remaining, fabric);
            }
            else
            {
                for (int h = 0; h < hops.Count - 1; h++)
                {
                    var (cell, stepLen, hopTravel) = hops[h];
                    Fraction lodgeFrac = Fraction.One - (-(stepLen / GlacialLodgementLengthMeters)).Exp();
                    VolumeM3 lodged = remaining * lodgeFrac;
                    if (lodged.CubicMeters() > Fraction.Zero)
                    {
                        remaining -= lodged;
                        AddSlice(source, cell, hopTravel, lodged, fabric);
                    }
                }
                var (termCell, _, termTravel) = hops[hops.Count - 1];
                AddSlice(source, termCell, termTravel, remaining, fabric);
            }
        }
        _inventory.ReleasedVolumeM3 += _inventory.QuarriedVolumeM3;
        _inventory.ExportedVolumeM3 += _inventory.IceExportedVolumeM3;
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
                int j = i + z * _width + x;
                if (j == i || (uint)j >= _basin.TotalGridCellCount || (uint)(i % _width + x) >= (uint)_width || !_owned(j)) continue;
                if (x != 0 && z != 0)
                {
                    int u = i + x, v = i + z * _width;
                    if ((!_owned(u) || bed(u) > level) && (!_owned(v) || bed(v) > level)) continue;
                }
                var slope = (level - bed(j)) / Length(i, j);
                if (slope <= grade) continue;
                steepest = j;
                grade = slope;
            }
            if (steepest < 0) return (i, distance);
            Meter length = Length(i, steepest);
            head += length * (grade - StageBPhysicsConstants.HillsideReposeSlopeTanFrac);
            if (head <= Meter.Zero) return (i, distance);
            distance += length;
            i = steepest;
        }
    }

    /// <summary>
    /// Advances rock detachment, hillslope runout, and fluvial bedload transport for one erosion interval.
    /// Copies and sorts <paramref name="sources"/> by cell index without mutating the caller's array.
    /// </summary>
    public void Advance(int step, Panel[] sources, IReadOnlyDictionary<int, Edge> competent, Func<int, Meter> bed)
    {
        if (step != _next)
            throw new InvalidOperationException("Expected consecutive full geological intervals.");
        _next++;
        if (step == 0) Ablate(bed);

        Panel[] orderedSources = sources.Length <= 1 ? sources : (Panel[])sources.Clone();
        if (orderedSources.Length > 1)
            Array.Sort(orderedSources, static (a, b) => a.Cell.CompareTo(b.Cell));

        foreach (var source in orderedSources)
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
        _inventory.ReleasedVolumeM3 += _inventory.Broken[step];

        if (_particles.Count == 0) return;
        // Complete lazy transfer from Vulkan on the owning thread before any
        // worker reads this interval's immutable surface.
        _ = bed(_particles[0].Cell);
        const int batch = 8192;
        Parallel.For(0, (_particles.Count + batch - 1) / batch, part =>
        {
            var paths = new Dictionary<int, (int Cell, Meter Distance)>();
            int end = Math.Min((part + 1) * batch, _particles.Count);
            for (int k = part * batch; k < end; k++)
            {
                var p = _particles[k];
                if (bed(p.Cell) > p.BaseBedElevMeters) continue;
                if (!paths.TryGetValue(p.Cell, out var path))
                    paths.Add(p.Cell, path = Runout(p.Cell, bed));
                if (path.Cell != p.Cell)
                {
                    p.Mode |= RockTransport.Rockfall;
                    p.TravelMeters += path.Distance;
                    p.Cell = path.Cell;
                }
                while (competent.TryGetValue(p.Cell, out var edge) && edge.ShearHeadMeters > p.ThresholdMeters)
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
                    p.TravelMeters += Length(p.Cell, j);
                    p.Cell = j;
                }
                if (p.Cell >= 0) p.BaseBedElevMeters = bed(p.Cell);
            }
        });
        int retained = 0;
        for (int k = 0; k < _particles.Count; k++)
        {
            var p = _particles[k];
            if (p.Cell < 0)
            {
                _inventory.RiverExports[step] += p.TotalVolumeM3;
                _inventory.ExportedVolumeM3 += p.TotalVolumeM3;
                _inventory.BouldersExported += p.Multiplicity;
                continue;
            }
            _particles[retained++] = p;
        }
        _particles.RemoveRange(retained, _particles.Count - retained);
    }

    public RockInventory Finish(Func<int, Meter> surfaceLocalMeters)
    {
        if (_next != StageBPhysicsConstants.ErosionSteps)
            throw new InvalidOperationException("Cannot publish an incomplete geological particle history.");
        var bed = surfaceLocalMeters;
        var occupied = new Dictionary<int, List<GeologyBuriedBoulder>>();
        var deposits = new Dictionary<(long, long), DepositPage>();
        Meter largest = Meter.Zero;

        Meter SupportAt(Particle p, Meter offsetX, Meter offsetZ)
        {
            int i = p.Cell;
            int sx = offsetX < Meter.Zero ? -1 : 1, sz = offsetZ < Meter.Zero ? -1 : 1;
            Fraction u = (offsetX / _dx).Abs(), v = (offsetZ / _dx).Abs();
            Meter Sample(int x, int z)
            {
                int j = i + x + z * _width;
                return (uint)(i % _width + x) < (uint)_width && (uint)j < _basin.TotalGridCellCount && _owned(j) ? bed(j) : bed(i);
            }
            Meter a = bed(i) + (Sample(sx, 0) - bed(i)) * u;
            Meter b = Sample(0, sz) + (Sample(sx, sz) - Sample(0, sz)) * u;
            return a + (b - a) * v;
        }

        bool Overlap(int i, Meter x, Meter z, Meter radius)
        {
            int reach = 1 + ((radius + largest) / _dx).FloorToInt();
            for (int row = Math.Max(0, i / _width - reach); row <= Math.Min(_basin.GridHeight - 1, i / _width + reach); row++)
            for (int col = Math.Max(0, i % _width - reach); col <= Math.Min(_width - 1, i % _width + reach); col++)
            {
                if (!occupied.TryGetValue(row * _width + col, out var neighbors)) continue;
                foreach (var b in neighbors)
                {
                    Fraction r = (radius + b.RadiusMeters) / _dx;
                    Fraction u = (x - b.XMeters) / _dx, v = (z - b.ZMeters) / _dx;
                    if (u * u + v * v < r * r) return true;
                }
            }
            return false;
        }

        // Uppermost exposed top wins a shared footprint. Keep BaseBedElevMeters unmodified and store
        // computed exposure/burial in a separate local array; source ID is the deterministic tie-breaker.
        int particleCount = _particles.Count;
        var ranked = new (Particle Particle, Meter BurialMeters, Meter ExposedTopMeters)[particleCount];
        for (int k = 0; k < particleCount; k++)
        {
            Particle p = _particles[k];
            Meter burialMeters = Meter.Max(Meter.Zero, bed(p.Cell) - p.BaseBedElevMeters);
            Meter exposedTopMeters = p.HeightMeters - burialMeters;
            ranked[k] = (p, burialMeters, exposedTopMeters);
        }

        Array.Sort(ranked, static (a, b) =>
        {
            Meter ar = a.ExposedTopMeters, br = b.ExposedTopMeters;
            return ar > br ? -1 : br > ar ? 1 : a.Particle.Id.CompareTo(b.Particle.Id);
        });

        var ties = new List<(long Id, int Index, int Ordinal)>();
        for (int first = 0; first < particleCount;)
        {
            Meter top = ranked[first].ExposedTopMeters;
            int end = first;
            ties.Clear();
            while (end < particleCount && ranked[end].ExposedTopMeters == top)
            {
                var entry = ranked[end];
                var p = entry.Particle;
                if (entry.BurialMeters >= p.HeightMeters)
                {
                    Matrix(p.Cell, p.TotalVolumeM3);
                }
                else
                {
                    ties.Add((p.Id, end, 0));
                    for (int j = 1; j < p.Multiplicity; ++j)
                        ties.Add((JointBlock.Key(_seed, p.SourceKey, j, 0) | long.MinValue, end, j));
                }
                ++end;
            }
            first = end;
            if (ties.Count > 1) ties.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            foreach (var (id, index, ordinal) in ties)
            {
                var entry = ranked[index];
                var p = entry.Particle;
                int i = p.Cell;
                Meter Offset(int axis) => _dx * (JointBlock.Draw(JointBlock.Key(_seed, id, ordinal, axis)) - Half);
                Meter ox = ordinal == 0 ? p.OffsetXMeters : Offset(1);
                Meter oz = ordinal == 0 ? p.OffsetZMeters : Offset(2);
                Meter x = X(i) + ox, z = Z(i) + oz;
                if (Overlap(i, x, z, p.RadiusMeters))
                {
                    Matrix(i, p.VolumeM3);
                    continue;
                }
                Meter sx = ordinal == 0 ? p.SourceXMeters : p.SourceXMeters - p.OffsetXMeters + ox;
                Meter sz = ordinal == 0 ? p.SourceZMeters : p.SourceZMeters - p.OffsetZMeters + oz;
                var footprint = new Footprint(p, id, x, z, SupportAt(p, ox, oz), entry.BurialMeters, sx, sz);
                var tile = Tile(i);
                if (!deposits.TryGetValue(tile, out var cell)) deposits[tile] = cell = new();
                cell.Add(footprint);
                if (!occupied.TryGetValue(i, out var bucket)) occupied[i] = bucket = new();
                bucket.Add(footprint.Deposit.Block);
                largest = Meter.Max(largest, p.RadiusMeters);
                _inventory.DepositedVolumeM3 += p.VolumeM3;
            }
        }
        foreach (var pair in deposits) _inventory.Cells.Add(pair.Key, pair.Value);
        _particles.Clear();
        return _inventory;
    }
}
