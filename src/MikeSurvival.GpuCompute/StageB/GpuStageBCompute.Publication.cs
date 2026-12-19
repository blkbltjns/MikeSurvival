using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using MikeSurvival.Model;

namespace MikeSurvival.GpuCompute;

public sealed partial class GpuStageBCompute
{
    internal bool ExerciseMappedGeology { get; init; }

    // A patch holds one 16-byte record per sub-cell column, aligned to a 4x4 (256-byte) chunk.
    // Atlas pages always end on record boundaries even when an 8x8 patch straddles pages.
    private sealed class ColumnAtlas
    {
        public const int PageSizeBytes = StageBLayout.ColumnPageBytes;
        private readonly List<byte[]> _pages;
        private readonly uint[] _flags;

        public ColumnAtlas(List<byte[]> pages, uint[] flags)
        {
            _pages = pages;
            _flags = flags;
        }

        public int Side(int cell) => StageBLayout.DecodeColumnSide(_flags[cell]);

        public float Value(int cell, int column, int component)
        {
            long address = StageBLayout.DecodeColumnByteOffset(_flags[cell]) + column * 16L + component * 4L;
            return BitConverter.ToSingle(_pages[(int)(address / PageSizeBytes)], (int)(address % PageSizeBytes));
        }

        public double RockMean(int cell)
        {
            int side = Side(cell);
            if (side == 1)
                return 0.0;
            int count = side * side;
            double sum = 0.0;
            for (int j = 0; j < count; j++)
                sum += Value(cell, j, 0);
            return sum / count;
        }

        public static double RockMean(in SampleView fields, int cell)
        {
            uint flag = fields.Flags[cell];
            int side = StageBLayout.DecodeColumnSide(flag);
            if (side == 1)
                return 0.0;
            long offset = StageBLayout.DecodeColumnByteOffset(flag);
            int count = side * side;
            double sum = 0.0;
            for (int j = 0; j < count; j++)
                sum += fields.Column(offset, j, 0);
            return sum / count;
        }

        public static BedDeparture[]? ReadColumns(in SampleView fields, int cell, float regolithMeters, out int side, out double rockMeanMeters)
        {
            uint flag = fields.Flags[cell];
            side = StageBLayout.DecodeColumnSide(flag);
            if (side == 1)
            {
                rockMeanMeters = 0.0;
                return null;
            }

            long offset = StageBLayout.DecodeColumnByteOffset(flag);
            var columns = new BedDeparture[side * side];
            double rockSum = 0.0;
            double soilSum = 0.0;
            for (int j = 0; j < columns.Length; j++)
            {
                float rock = fields.Column(offset, j, 0);
                float soil = fields.Column(offset, j, 1);
                if (!float.IsFinite(rock) || !float.IsFinite(soil) || soil < 0f)
                    throw new InvalidOperationException("Invalid sub-cell geological column elevation or regolith depth.");
                rockSum += rock;
                soilSum += soil;
            }

            rockMeanMeters = rockSum / columns.Length;
            double meanSoil = soilSum / columns.Length;
            // Distribute material gained since the last column update uniformly;
            // removal scales each column proportionally to its available store.
            double fraction = meanSoil > regolithMeters ? regolithMeters / meanSoil : 1.0;
            bool varied = false;
            for (int j = 0; j < columns.Length; j++)
            {
                double rockDeparture = fields.Column(offset, j, 0) - rockMeanMeters;
                double excessSoil = (fields.Column(offset, j, 1) - meanSoil) * fraction;
                columns[j] = new BedDeparture(Meter.Create(rockDeparture), Meter.Create(excessSoil));
                varied |= rockDeparture != 0.0 || excessSoil != 0.0;
            }
            return varied ? columns : null;
        }
    }

    private readonly struct PublishedCellSample
    {
        public readonly Meter SurfaceElevLocalMeters;
        public readonly Meter RegolithDepthMeters;
        public readonly Meter GrainD50Meters;
        public readonly Fraction BedrockErodibilityFactor;
        public readonly Fraction FractureWeaknessFrac;
        public readonly DischargeM3PerSec BankfullDischargeM3PerSec;
        public readonly Meter BedCarveMeters;
        public readonly RefinedBedPatch? Patch;

        public PublishedCellSample(
            Meter surfaceElevLocalMeters,
            Meter regolithDepthMeters,
            Meter grainD50Meters,
            Fraction bedrockErodibilityFactor,
            Fraction fractureWeaknessFrac,
            DischargeM3PerSec bankfullDischargeM3PerSec,
            Meter bedCarveMeters,
            RefinedBedPatch? patch)
        {
            SurfaceElevLocalMeters = surfaceElevLocalMeters;
            RegolithDepthMeters = regolithDepthMeters;
            GrainD50Meters = grainD50Meters;
            BedrockErodibilityFactor = bedrockErodibilityFactor;
            FractureWeaknessFrac = fractureWeaknessFrac;
            BankfullDischargeM3PerSec = bankfullDischargeM3PerSec;
            BedCarveMeters = bedCarveMeters;
            Patch = patch;
        }
    }

    private static Meter NeighborSurfaceOrSelf(
        in SampleView samples,
        ReadOnlySpan<float> bed,
        ReadOnlySpan<float> regolith,
        double baseElevLocalMeters,
        int nx,
        int nz,
        int gridWidth,
        int gridHeight,
        int tilesX,
        uint[] directory,
        Meter selfSurfaceMeters)
    {
        if ((uint)nx >= (uint)gridWidth || (uint)nz >= (uint)gridHeight)
            return selfSurfaceMeters;
        int neighborPacked = PackedGrid.Pack(nz * gridWidth + nx, gridWidth, tilesX, directory);
        if ((samples.Flags[neighborPacked] & StageBLayout.FlagInBasin) == 0u)
            return selfSurfaceMeters;
        double neighborRockMeanMeters = ColumnAtlas.RockMean(in samples, neighborPacked);
        return Meter.Create(baseElevLocalMeters + bed[neighborPacked] + neighborRockMeanMeters + regolith[neighborPacked]);
    }

    private static PublishedCellSample MaterializeCell(
        in SampleView samples,
        ReadOnlySpan<float> initialSurface,
        ReadOnlySpan<float> bed,
        ReadOnlySpan<float> regolith,
        ReadOnlySpan<float> grain,
        ReadOnlySpan<float> erodibility,
        ReadOnlySpan<float> rockWeakness,
        ReadOnlySpan<float> discharge,
        double baseElevLocalMeters,
        int gridWidth,
        int gridHeight,
        int tilesX,
        uint[] directory,
        int logicalCell,
        int packedCell,
        int singleOutletCell,
        DischargeM3PerSec pourPointOutflowM3PerSec)
    {
        BedDeparture[]? columns = ColumnAtlas.ReadColumns(in samples, packedCell, regolith[packedCell], out int side, out double rockMeanMeters);
        Meter surfaceMeters = Meter.Create(baseElevLocalMeters + bed[packedCell] + rockMeanMeters + regolith[packedCell]);
        RefinedBedPatch? patch = null;
        if (columns is not null)
        {
            int x = logicalCell % gridWidth;
            int z = logicalCell / gridWidth;
            Meter surfaceW = NeighborSurfaceOrSelf(in samples, bed, regolith, baseElevLocalMeters, x - 1, z, gridWidth, gridHeight, tilesX, directory, surfaceMeters);
            Meter surfaceE = NeighborSurfaceOrSelf(in samples, bed, regolith, baseElevLocalMeters, x + 1, z, gridWidth, gridHeight, tilesX, directory, surfaceMeters);
            Meter surfaceN = NeighborSurfaceOrSelf(in samples, bed, regolith, baseElevLocalMeters, x, z - 1, gridWidth, gridHeight, tilesX, directory, surfaceMeters);
            Meter surfaceS = NeighborSurfaceOrSelf(in samples, bed, regolith, baseElevLocalMeters, x, z + 1, gridWidth, gridHeight, tilesX, directory, surfaceMeters);
            Meter macroSlopeX = RefinedBedPatch.Minmod(surfaceMeters - surfaceW, surfaceE - surfaceMeters);
            Meter macroSlopeZ = RefinedBedPatch.Minmod(surfaceMeters - surfaceN, surfaceS - surfaceMeters);
            patch = RefinedBedPatch.WithMissingMacroSlope(side, columns, macroSlopeX, macroSlopeZ);
        }
        Meter regolithMeters = Meter.Create(regolith[packedCell]);
        Meter grainMeters = Meter.Create(grain[packedCell]);
        Fraction erodFactor = Fraction.Of(erodibility[packedCell]);
        Fraction weaknessFrac = Fraction.Of(rockWeakness[packedCell]);
        DischargeM3PerSec flowM3PerSec = logicalCell == singleOutletCell
            ? pourPointOutflowM3PerSec
            : DischargeM3PerSec.M3PerSec(discharge[packedCell]);
        Meter carveMeters = Meter.Max(Meter.Zero, Meter.Create(baseElevLocalMeters + initialSurface[packedCell]) - surfaceMeters);
        return new PublishedCellSample(
            surfaceMeters,
            regolithMeters,
            grainMeters,
            erodFactor,
            weaknessFrac,
            flowM3PerSec,
            carveMeters,
            patch);
    }

    private StageBSubBasinOutput PublishWatershed(
        StageBSubBasinInput input,
        PackedGrid grid,
        double baseElevLocalMeters,
        SolveReadbackPayload readback)
    {
        UnifiedSubBasinDescriptor domain = input.Basin;
        var atlas = new ColumnAtlas(readback.ColumnPages, readback.Flags);
        int singleOutletCell = readback.Outlets.Length == 1 ? readback.Outlets[0].Face.LogicalCell : -1;
        DischargeM3PerSec pourPointOutflow = DischargeM3PerSec.FromRunoff(
            StageBPhysicsConstants.FormativeRunoffRateMps,
            StageBPhysicsConstants.CellAreaM2 * Fraction.Of(domain.InBasinCellCount));

        Meter SampleSurface(int packedCell)
            => Meter.Create(baseElevLocalMeters + readback.Bed[packedCell] + atlas.RockMean(packedCell) + readback.Regolith[packedCell]);

        RockInventory rocks = readback.History.Finish(index => SampleSurface(grid.Pack(index)));
        StageBBedDiagnostics diagnostics = InspectBed(
            input,
            grid,
            baseElevLocalMeters,
            readback.Bed,
            readback.Regolith,
            atlas,
            readback.MaxFluvialUndershootMeters);

        var packed = new StageBSubBasinOutput(domain, input.ValleyDatumAslMeters, pourPointOutflow);
        packed.AttachGeologicalState(rocks, diagnostics, outlets: Array.AsReadOnly(readback.Outlets));
        SumExports(packed, readback.Outlets);

        var fields = new PublishedFields(
            [
                readback.InitialSurface,
                readback.Bed,
                readback.Regolith,
                readback.Grain,
                readback.Erodibility,
                readback.RockWeakness,
                readback.Discharge,
            ],
            readback.Flags,
            readback.ColumnPages,
            input.PublishPages,
            input.MapPublishedFields || ExerciseMappedGeology);

        packed.ReadPage = CreateReader(packed, baseElevLocalMeters, singleOutletCell, grid.TilesX, grid.Directory, fields);
        if (input.PublishPages)
            return packed;

        try
        {
            StageBSubBasinOutput result;
            if (domain.InteriorL3Cells.Length == 0)
            {
                int width = domain.GridWidth;
                int height = domain.GridHeight;
                int cellCount = checked(width * height);
                var surfArr = new Meter[cellCount];
                var regArr = new Meter[cellCount];
                var bedArr = new Meter[cellCount];
                var d50Arr = new Meter[cellCount];
                var erodArr = new Fraction[cellCount];
                var weaknessArr = new Fraction[cellCount];
                var bankQArr = new DischargeM3PerSec[cellCount];
                var inBasinMask = new bool[cellCount];
                var carveArr = new Meter[cellCount];
                var patches = new Dictionary<int, RefinedBedPatch>();
                Meter minLocalSeaLevel = -input.ValleyDatumAslMeters;
                object patchGate = new();

                Parallel.For(0, height, z =>
                {
                    using var samples = new SampleView(fields);
                    ReadOnlySpan<float> initialSpan = samples.Plane(0);
                    ReadOnlySpan<float> bedSpan = samples.Plane(1);
                    ReadOnlySpan<float> regolithSpan = samples.Plane(2);
                    ReadOnlySpan<float> grainSpan = samples.Plane(3);
                    ReadOnlySpan<float> erodSpan = samples.Plane(4);
                    ReadOnlySpan<float> weaknessSpan = samples.Plane(5);
                    ReadOnlySpan<float> dischargeSpan = samples.Plane(6);

                    Dictionary<int, RefinedBedPatch>? rowPatches = null;
                    int rowBase = z * width;
                    for (int x = 0; x < width; x++)
                    {
                        int logical = rowBase + x;
                        int packedCell = PackedGrid.Pack(logical, width, grid.TilesX, grid.Directory);
                        if ((samples.Flags[packedCell] & StageBLayout.FlagInBasin) == 0u)
                            continue;

                        inBasinMask[logical] = true;
                        PublishedCellSample cell = MaterializeCell(
                            in samples,
                            initialSpan,
                            bedSpan,
                            regolithSpan,
                            grainSpan,
                            erodSpan,
                            weaknessSpan,
                            dischargeSpan,
                            baseElevLocalMeters,
                            width,
                            height,
                            grid.TilesX,
                            grid.Directory,
                            logical,
                            packedCell,
                            singleOutletCell,
                            packed.PourPointBankfullOutflowM3PerSec);

                        surfArr[logical] = cell.SurfaceElevLocalMeters;
                        regArr[logical] = cell.RegolithDepthMeters;
                        bedArr[logical] = Meter.Max(minLocalSeaLevel, cell.SurfaceElevLocalMeters - cell.RegolithDepthMeters);
                        d50Arr[logical] = cell.GrainD50Meters;
                        erodArr[logical] = cell.BedrockErodibilityFactor;
                        weaknessArr[logical] = cell.FractureWeaknessFrac;
                        bankQArr[logical] = cell.BankfullDischargeM3PerSec;
                        carveArr[logical] = cell.BedCarveMeters;
                        if (cell.Patch is not null)
                            (rowPatches ??= new Dictionary<int, RefinedBedPatch>()).Add(logical, cell.Patch);
                    }

                    if (rowPatches is not null)
                    {
                        lock (patchGate)
                        {
                            foreach (var kv in rowPatches)
                                patches.Add(kv.Key, kv.Value);
                        }
                    }
                });

                result = new StageBSubBasinOutput(
                    domain,
                    input.ValleyDatumAslMeters,
                    surfArr,
                    regArr,
                    bedArr,
                    d50Arr,
                    erodArr,
                    weaknessArr,
                    bankQArr,
                    inBasinMask,
                    pourPointOutflow,
                    carveArr);
                result.AttachGeologicalState(
                    rocks,
                    diagnostics,
                    columns: new RefinedBed(patches),
                    outlets: Array.AsReadOnly(readback.Outlets));
                SumExports(result, readback.Outlets);
            }
            else
            {
                var pages = new StageBL3Container[domain.InteriorL3Cells.Length];
                Parallel.For(0, pages.Length, i =>
                {
                    var (ix, iz) = domain.InteriorL3Cells[i];
                    pages[i] = packed.ReadPage(ix, iz, domain.Id);
                });
                result = StageBL3Container.ReconstructSubBasinOutput(
                    domain,
                    input.ValleyDatumAslMeters,
                    pourPointOutflow,
                    pages,
                    rocks: rocks,
                    outlets: Array.AsReadOnly(readback.Outlets),
                    sedimentExportVolumesM3: packed.SedimentExportVolumesM3,
                    sedimentExportSizesMeters: packed.SedimentExportSizesMeters,
                    bedDiagnostics: diagnostics);
            }

            return result;
        }
        finally
        {
            fields.Dispose();
        }
    }

    // Keep the completed reader detached from the solver stack so the delegate never retains
    // temporary packed flags or GPU readback buffers beyond the lifetime of PublishedFields.
    private static Func<long, long, UnifiedSubBasinId, StageBL3Container> CreateReader(
        StageBSubBasinOutput packed,
        double baseElevLocalMeters,
        int singleOutletCell,
        int tilesX,
        uint[] directory,
        PublishedFields fields)
    {
        UnifiedSubBasinDescriptor domain = packed.Basin;
        return Read;

        StageBL3Container Read(long ix, long iz, UnifiedSubBasinId owner)
        {
            if (owner != domain.Id)
                throw new ArgumentException("A terrain L3 page cannot be assigned to a different sub-basin.", nameof(owner));

            const int side = StageBL3Container.SideL0;
            const int cellCount = side * side;
            int originX = checked((int)(ix - domain.OriginL3Ix) * side);
            int originZ = checked((int)(iz - domain.OriginL3Iz) * side);
            if (originX < 0 || originZ < 0 || originX > domain.GridWidth - side || originZ > domain.GridHeight - side)
                throw new InvalidOperationException($"Requested L3 page ({ix}, {iz}) lies outside the solved sub-basin.");

            using var samples = new SampleView(fields);
            ReadOnlySpan<float> initial = samples.Plane(0);
            ReadOnlySpan<float> bed = samples.Plane(1);
            ReadOnlySpan<float> regolith = samples.Plane(2);
            ReadOnlySpan<float> grain = samples.Plane(3);
            ReadOnlySpan<float> erodibility = samples.Plane(4);
            ReadOnlySpan<float> rockWeakness = samples.Plane(5);
            ReadOnlySpan<float> discharge = samples.Plane(6);

            var surfaceArr = new Meter[cellCount];
            var regolithArr = new Meter[cellCount];
            var grainArr = new Meter[cellCount];
            var erodArr = new Fraction[cellCount];
            var weaknessArr = new Fraction[cellCount];
            var flowArr = new DischargeM3PerSec[cellCount];
            var carveArr = new Meter[cellCount];
            Dictionary<int, RefinedBedPatch>? detailPatches = null;

            for (int j = 0; j < cellCount; ++j)
            {
                int logical = (originZ + j / side) * domain.GridWidth + originX + j % side;
                int packedCell = PackedGrid.Pack(logical, domain.GridWidth, tilesX, directory);
                if ((samples.Flags[packedCell] & StageBLayout.FlagInBasin) == 0u)
                    throw new InvalidOperationException($"Requested L3 page ({ix}, {iz}) contains cells outside the solved sub-basin.");

                PublishedCellSample cell = MaterializeCell(
                    in samples,
                    initial,
                    bed,
                    regolith,
                    grain,
                    erodibility,
                    rockWeakness,
                    discharge,
                    baseElevLocalMeters,
                    domain.GridWidth,
                    domain.GridHeight,
                    tilesX,
                    directory,
                    logical,
                    packedCell,
                    singleOutletCell,
                    packed.PourPointBankfullOutflowM3PerSec);

                surfaceArr[j] = cell.SurfaceElevLocalMeters;
                regolithArr[j] = cell.RegolithDepthMeters;
                grainArr[j] = cell.GrainD50Meters;
                erodArr[j] = cell.BedrockErodibilityFactor;
                weaknessArr[j] = cell.FractureWeaknessFrac;
                flowArr[j] = cell.BankfullDischargeM3PerSec;
                carveArr[j] = cell.BedCarveMeters;
                if (cell.Patch is not null)
                    (detailPatches ??= new Dictionary<int, RefinedBedPatch>()).Add(j, cell.Patch);
            }

            var page = new StageBL3Container(
                ix,
                iz,
                owner,
                packed.ValleyDatumAslMeters,
                surfaceArr,
                regolithArr,
                grainArr,
                erodArr,
                weaknessArr,
                flowArr,
                carveArr);
            page.AttachSurface(
                detailPatches is null ? RefinedBed.Empty : new RefinedBed(detailPatches),
                packed.Rocks.At(ix, iz));
            return page;
        }
    }

    private sealed class PublishedFields
    {
        public readonly int Count;
        public readonly float[][]? Planes;
        public readonly uint[]? Flags;
        public readonly List<byte[]>? Atlas;
        public readonly MemoryMappedViewAccessor? View;
        private readonly long _memoryPressureBytes;
        private int _disposed;

        public PublishedFields(float[][] planes, uint[] flags, List<byte[]> atlas, bool publish, bool forceMemoryMap)
        {
            Count = flags.Length;
            long totalBytes = 32L * Count;
            foreach (byte[] page in atlas)
                totalBytes += page.Length;

            if (!publish || (!forceMemoryMap && totalBytes <= Array.MaxLength))
            {
                Planes = planes;
                Flags = flags;
                Atlas = atlas;
                GC.SuppressFinalize(this);
                return;
            }

            using var file = TemporaryPublication.Open(totalBytes);
            foreach (float[] plane in planes)
                WriteSpan(MemoryMarshal.AsBytes(plane.AsSpan()));
            WriteSpan(MemoryMarshal.AsBytes(flags.AsSpan()));
            foreach (byte[] page in atlas)
                WriteSpan(page);

            if (file.Position != totalBytes)
                throw new InvalidDataException("Published Stage B field byte length does not match expected total.");

            using var map = MemoryMappedFile.CreateFromFile(
                file,
                null,
                0,
                MemoryMappedFileAccess.Read,
                HandleInheritability.None,
                leaveOpen: true);
            View = map.CreateViewAccessor(0, totalBytes, MemoryMappedFileAccess.Read);
            if (totalBytes > 0L)
            {
                GC.AddMemoryPressure(totalBytes);
                _memoryPressureBytes = totalBytes;
            }

            void WriteSpan(ReadOnlySpan<byte> data)
            {
                while (!data.IsEmpty)
                {
                    int chunk = Math.Min(data.Length, ColumnAtlas.PageSizeBytes);
                    file.Write(data[..chunk]);
                    data = data[chunk..];
                }
            }
        }

        internal void Dispose()
        {
            ReleaseResources(disposing: true);
            GC.SuppressFinalize(this);
        }

        private void ReleaseResources(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            if (disposing)
                View?.Dispose();
            if (_memoryPressureBytes > 0L)
                GC.RemoveMemoryPressure(_memoryPressureBytes);
        }

        ~PublishedFields() => ReleaseResources(disposing: false);
    }

    // Borrows a single mapped pointer for the duration of one 54 m page read;
    // only materialized unit-typed arrays escape the reader scope.
    private readonly unsafe ref struct SampleView
    {
        private readonly PublishedFields _fields;
        private readonly byte* _start;

        public SampleView(PublishedFields fields)
        {
            _fields = fields;
            _start = null;
            if (fields.View is { } view)
            {
                byte* data = null;
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
                _start = data + view.PointerOffset;
            }
        }

        public void Dispose()
        {
            _fields.View?.SafeMemoryMappedViewHandle.ReleasePointer();
            GC.KeepAlive(_fields);
        }

        public ReadOnlySpan<uint> Flags => _start == null
            ? _fields.Flags
            : new ReadOnlySpan<uint>(_start + 28L * _fields.Count, _fields.Count);

        public ReadOnlySpan<float> Plane(int fieldIndex) => _start == null
            ? _fields.Planes![fieldIndex]
            : new ReadOnlySpan<float>(_start + 4L * fieldIndex * _fields.Count, _fields.Count);

        public float Column(long offsetBytes, int column, int component)
        {
            const int pageSizeBytes = ColumnAtlas.PageSizeBytes;
            long address = offsetBytes + column * 16L + component * 4L;
            if (_start == null)
                return BitConverter.ToSingle(_fields.Atlas![(int)(address / pageSizeBytes)], (int)(address % pageSizeBytes));
            address += 32L * _fields.Count;
            if (address > _fields.View!.Capacity - 4L)
                throw new InvalidDataException("Sub-cell column address lies outside the published Stage B atlas.");
            return *(float*)(_start + address);
        }
    }

    private static StageBBedDiagnostics InspectBed(
        StageBSubBasinInput input,
        PackedGrid grid,
        double baseElevLocalMeters,
        float[] bed,
        float[] regolith,
        ColumnAtlas atlas,
        Meter maxFluvialUndershootMeters)
    {
        var exteriorControls = new Dictionary<int, double>();
        foreach (var face in input.Basin.OutletFaces)
        {
            if (face.ControlAslMeters is Meter elevation)
                exteriorControls.Add(face.LogicalCell, (elevation - input.ValleyDatumAslMeters).Meters().ToDisplayDouble() - baseElevLocalMeters);
        }

        double maxExposedPitMeters = 0.0;
        double weatheringAtDeepestMeters = 0.0;
        double maxPitBeforeWeatheringMeters = 0.0;
        double maxParentMeanDeficitMeters = 0.0;
        object gate = new();

        Parallel.For(
            0,
            (grid.Count + 65535) / 65536,
            new ParallelOptions { MaxDegreeOfParallelism = input.BackgroundMode is not null ? 2 : -1 },
            part =>
            {
                double rawPit = 0.0;
                double convertedWeather = 0.0;
                double adjustedPit = 0.0;
                double coarseDeficit = 0.0;
                int end = Math.Min(grid.Count, (part + 1) * 65536);

                for (int k = part * 65536; k < end; k++)
                {
                    int side = atlas.Side(k);
                    if (side == 1)
                        continue;
                    int logicalIndex = grid.Logical(k);
                    if (logicalIndex < 0 || !grid.IsOwned(logicalIndex))
                        continue;

                    int gx = logicalIndex % grid.Width;
                    int gz = logicalIndex / grid.Width;
                    double parentBed = bed[k] + atlas.RockMean(k);
                    double lowestNeighborBed = parentBed;
                    if (exteriorControls.TryGetValue(logicalIndex, out double externalControl))
                        lowestNeighborBed = Math.Min(lowestNeighborBed, externalControl);
                    double externalFloor = lowestNeighborBed;

                    for (int d = 0; d < 8; d++)
                    {
                        int nx = gx + StageBLayout.Dx8[d];
                        int nz = gz + StageBLayout.Dz8[d];
                        if ((uint)nx >= (uint)grid.Width || (uint)nz >= (uint)grid.Height)
                            continue;
                        int neighborLogical = nz * grid.Width + nx;
                        if (grid.IsOwned(neighborLogical))
                        {
                            int neighborPacked = grid.Pack(neighborLogical);
                            lowestNeighborBed = Math.Min(lowestNeighborBed, bed[neighborPacked] + atlas.RockMean(neighborPacked));
                        }
                    }

                    for (int j = 0; j < side * side; j++)
                    {
                        double rock = (double)bed[k] + atlas.Value(k, j, 0);
                        float rawAlteration = atlas.Value(k, j, 3);
                        if (!float.IsFinite(rawAlteration) || rawAlteration < 0f)
                            throw new InvalidOperationException("Invalid sub-cell weathering alteration depth.");
                        double alteration = rawAlteration;
                        coarseDeficit = Math.Max(coarseDeficit, lowestNeighborBed - rock - alteration);
                        if (rock >= parentBed)
                            continue;

                        double fineFloor = externalFloor;
                        int stride = 8 / side;
                        int x0 = (j % side) * stride;
                        int z0 = (j / side) * stride;
                        // Inspect the one-sample ring on the finest 8x8 sub-cell lattice.
                        for (int a = z0 - 1; a <= z0 + stride; a++)
                        for (int b = x0 - 1; b <= x0 + stride; b++)
                        {
                            if ((uint)(a - z0) < (uint)stride && (uint)(b - x0) < (uint)stride)
                                continue;
                            int nx = gx + (b >> 3);
                            int nz = gz + (a >> 3);
                            if ((uint)nx >= (uint)grid.Width || (uint)nz >= (uint)grid.Height)
                                continue;
                            int otherLogical = nz * grid.Width + nx;
                            if (!grid.IsOwned(otherLogical))
                                continue;
                            int otherPacked = grid.Pack(otherLogical);
                            int otherSide = atlas.Side(otherPacked);
                            int col = ((a & 7) * otherSide / 8) * otherSide + (b & 7) * otherSide / 8;
                            double level = bed[otherPacked];
                            if (otherSide > 1)
                                level += atlas.Value(otherPacked, col, 0);
                            fineFloor = Math.Min(fineFloor, level);
                        }

                        adjustedPit = Math.Max(adjustedPit, fineFloor - rock - alteration);
                        if (fineFloor - rock > rawPit && (regolith[k] == 0f || atlas.Value(k, j, 1) == 0f))
                        {
                            rawPit = fineFloor - rock;
                            convertedWeather = alteration;
                        }
                    }
                }

                lock (gate)
                {
                    if (rawPit > maxExposedPitMeters || (rawPit == maxExposedPitMeters && convertedWeather > weatheringAtDeepestMeters))
                    {
                        maxExposedPitMeters = rawPit;
                        weatheringAtDeepestMeters = convertedWeather;
                    }
                    maxPitBeforeWeatheringMeters = Math.Max(maxPitBeforeWeatheringMeters, adjustedPit);
                    maxParentMeanDeficitMeters = Math.Max(maxParentMeanDeficitMeters, coarseDeficit);
                }
            });

        return new StageBBedDiagnostics(
            maxFluvialUndershootMeters,
            Meter.Create(maxPitBeforeWeatheringMeters),
            Meter.Create(weatheringAtDeepestMeters),
            Meter.Create(maxParentMeanDeficitMeters));
    }
}
