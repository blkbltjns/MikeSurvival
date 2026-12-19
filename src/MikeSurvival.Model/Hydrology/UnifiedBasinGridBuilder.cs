using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MikeSurvival.Model;

public static partial class UnifiedWatershedPartition
{
    private static readonly Fraction Inv3 = Fraction.Of(1.0 / 3.0);
    private static readonly Fraction NorthnessSlopeEpsilon = Fraction.Of(0.04);

    // [D] Equilibrium Front Range baseline canopy constants for static routing grids
    private static readonly Meter BaselineTreelineLowAslMeters = Meter.Create(3320.0);
    private static readonly Meter BaselineTreelineHighAslMeters = Meter.Create(3550.0);
    private static readonly Meter BaselineMontaneLowAslMeters = Meter.Create(2550.0);
    private static readonly Meter BaselineMontaneHighAslMeters = Meter.Create(2850.0);
    private static readonly Fraction BaselineMontaneBaseWeightFrac = Fraction.Of(0.55);
    private static readonly Fraction BaselineMontaneGainFrac = Fraction.Of(0.45);
    private static readonly Fraction BaselineSteepSlopeStartFrac = Fraction.Of(0.55);
    private static readonly Fraction BaselineSteepSlopeEndFrac = Fraction.Of(0.90);
    private static readonly Meter BaselineSoilCoverStartMeters = Meter.Create(0.08);
    private static readonly Meter BaselineSoilCoverFullMeters = Meter.Create(0.35);
    private static readonly Fraction BaselineMaxCanopyCoverFrac = Fraction.Of(0.78);
    private static readonly LeafAreaIndex BaselineFullCanopyLai = LeafAreaIndex.Of(Fraction.Of(4.2));
    private static readonly Fraction BaselineSnowInterceptFrac = Fraction.Of(0.38);
    private static readonly Fraction BaselineMinSnowPassFrac = Fraction.Of(0.55);
    private static readonly Meter BareGroundRootDepthMeters = Meter.Create(0.10);
    private static readonly Meter CanopyRootDepthSpanMeters = Meter.Create(1.10);

    /// <summary>
    /// Dense diagnostic view of a complete drainage, including its private contributors.
    /// A survey without a historical backend describes only the initial pre-erosion surface.
    /// Always uses the deterministic Front Range equilibrium canopy baseline so static grids
    /// remain strictly observer-independent regardless of Ecohydrology load state.
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        TerrainField terrainField,
        UnifiedSubBasinDescriptor descriptor)
    {
        if (terrainField is null) throw new ArgumentNullException(nameof(terrainField));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));
        if (!terrainField.StageBCoverage.HasGpuCompute)
            return BuildStatic2mBasinGrid(terrainField.VoronoiTerrain, terrainField.Geology, descriptor);

        var compact = BuildRoutingGrid(terrainField, descriptor);
        var cells = new UnifiedCell2mStatic[checked(descriptor.GridWidth * descriptor.GridHeight)];
        Parallel.For(0, compact.Count, i => cells[compact.Logical(i)] = compact.GetCell(i));
        var patches = new Dictionary<int, RefinedBedPatch>();
        foreach (var patch in compact.Columns.Patches)
            patches.Add(compact.Logical(patch.Key), patch.Value);
        return new UnifiedBasinStaticGrid(descriptor, cells, new RefinedBed(patches))
            { SurfaceBlocks = compact.SurfaceBlocks };
    }

    /// <summary>
    /// Fast parallel 2 m static grid builder directly over <see cref="VoronoiRockiesTerrain"/> and
    /// <see cref="RockiesGeologyField"/> (without requiring an eroded-surface solve).
    /// </summary>
    public static UnifiedBasinStaticGrid BuildStatic2mBasinGrid(
        VoronoiRockiesTerrain voronoi,
        RockiesGeologyField geology,
        UnifiedSubBasinDescriptor descriptor)
    {
        if (voronoi is null) throw new ArgumentNullException(nameof(voronoi));
        if (geology is null) throw new ArgumentNullException(nameof(geology));
        if (descriptor is null) throw new ArgumentNullException(nameof(descriptor));

        int w2 = descriptor.GridWidth;
        int h2 = descriptor.GridHeight;
        int total2 = checked(w2 * h2);
        long originL3Ix = descriptor.OriginL3Ix;
        long originL3Iz = descriptor.OriginL3Iz;
        const int cellsPerL3 = WorldGrid.L0PerL3Axis;

        // Warm covering Voronoi sectors in parallel up front
        Meter maxX = descriptor.OriginXMeters + descriptor.CellSizeMeters * Fraction.Of(w2);
        Meter maxZ = descriptor.OriginZMeters + descriptor.CellSizeMeters * Fraction.Of(h2);
        voronoi.EnsureRegionSolved(descriptor.OriginXMeters, maxX, descriptor.OriginZMeters, maxZ);

        // Collect interior + 1-ring halo L3 cells (ensures exact central-diff normals)
        (long Ix, long Iz)[] interior = descriptor.InteriorL3Cells;
        int maxL3CountX = w2 / cellsPerL3;
        int maxL3CountZ = h2 / cellsPerL3;
        var activeSet = new HashSet<(long Ix, long Iz)>(interior.Length * 2);
        for (int i = 0; i < interior.Length; i++)
        {
            (long ix, long iz) = interior[i];
            activeSet.Add((ix, iz));
            for (int d = 0; d < 8; d++)
            {
                long nx = ix + Dx8[d];
                long nz = iz + Dz8[d];
                if (nx >= originL3Ix && nx < originL3Ix + maxL3CountX &&
                    nz >= originL3Iz && nz < originL3Iz + maxL3CountZ)
                {
                    activeSet.Add((nx, nz));
                }
            }
        }

        var inBasinMask = new bool[total2];
        Parallel.For(0, interior.Length, i =>
        {
            (long ix, long iz) = interior[i];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < cellsPerL3; lx++)
                    inBasinMask[row + lx] = true;
            }
        });

        var elevAsl = new Meter[total2];
        var regDepth = new Meter[total2];
        var d50 = new Meter[total2];
        var hasElev = new bool[total2];
        var activeTiles = new (long Ix, long Iz)[activeSet.Count];
        activeSet.CopyTo(activeTiles);

        // 1. Parallel 2 m Voronoi elevation extraction across active L3 tiles (interior + 1-ring halo)
        Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
        Parallel.For(0, activeTiles.Length, ti =>
        {
            (long ix, long iz) = activeTiles[ti];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            Meter x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix);
            Meter z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz);

            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                Meter wz = z0 + step2 * (Fraction.Of(lz) + F0_5);
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < cellsPerL3; lx++)
                {
                    Meter wx = x0 + step2 * (Fraction.Of(lx) + F0_5);
                    int idx = row + lx;
                    elevAsl[idx] = voronoi.SampleElevationAslMeters(wx, wz);
                    hasElev[idx] = true;
                }
            }
        });

        // 2. Parallel 6 m -> 2 m regolith extraction using aligned corner derivatives + culled tile lithology
        PopulateRegolithForL3Tiles(
            activeTiles,
            geology,
            voronoi.ValleyDatumAslMeters,
            originL3Ix,
            originL3Iz,
            w2,
            h2,
            elevAsl,
            hasElev,
            regDepth,
            d50);

        return FinalizeStaticCellsFromElevationAndRegolith(descriptor, elevAsl, regDepth, d50, inBasinMask, hasElev);
    }

    private static void SampleCornerTerrain(
        Meter[] elevAsl,
        bool[] hasElev,
        int w2,
        int h2,
        Meter gridOriginX,
        Meter gridOriginZ,
        int gxRight,
        int gzDown,
        Meter cornerX,
        Meter cornerZ,
        out Meter cornerElevAsl,
        out Fraction dxSlp,
        out Fraction dzSlp,
        out CurvaturePerMeter laplacian)
    {
        bool Valid(int x, int z) => (uint)x < (uint)w2 && (uint)z < (uint)h2 && hasElev[z * w2 + x];
        Meter At(int x, int z) => elevAsl[z * w2 + x];

        int gxLeft = gxRight - 1;
        int gzUp = gzDown - 1;
        if (Valid(gxLeft, gzUp) && Valid(gxRight, gzUp) && Valid(gxLeft, gzDown) && Valid(gxRight, gzDown))
        {
            Meter h00 = At(gxLeft, gzUp);
            Meter h10 = At(gxRight, gzUp);
            Meter h01 = At(gxLeft, gzDown);
            Meter h11 = At(gxRight, gzDown);

            cornerElevAsl = (h00 + h10 + h01 + h11) * F0_25;
            // Corner sits halfway between gxLeft and gxRight (2 m apart), so averaging top/bottom 2 m differences divides by 4 m.
            dxSlp = ((h10 - h00) + (h11 - h01)) / Meter.Create(4.0);
            dzSlp = ((h01 - h00) + (h11 - h10)) / Meter.Create(4.0);

            Fraction d2x = F0;
            if (Valid(gxLeft - 1, gzUp) && Valid(gxLeft - 1, gzDown)
                && Valid(gxRight + 1, gzUp) && Valid(gxRight + 1, gzDown))
            {
                Meter hWW = (At(gxLeft - 1, gzUp) + At(gxLeft - 1, gzDown)) * F0_5;
                Meter hW = (h00 + h01) * F0_5;
                Meter hE = (h10 + h11) * F0_5;
                Meter hEE = (At(gxRight + 1, gzUp) + At(gxRight + 1, gzDown)) * F0_5;
                // Second derivative across symmetrically spaced (-3, -1, +1, +3) m samples: ((hEE - hE)/2 - (hW - hWW)/2) / 4 m
                d2x = (hEE - hE - hW + hWW).Meters() * Fraction.Of(0.125);
            }

            Fraction d2z = F0;
            if (Valid(gxLeft, gzUp - 1) && Valid(gxRight, gzUp - 1)
                && Valid(gxLeft, gzDown + 1) && Valid(gxRight, gzDown + 1))
            {
                Meter hNN = (At(gxLeft, gzUp - 1) + At(gxRight, gzUp - 1)) * F0_5;
                Meter hN = (h00 + h10) * F0_5;
                Meter hS = (h01 + h11) * F0_5;
                Meter hSS = (At(gxLeft, gzDown + 1) + At(gxRight, gzDown + 1)) * F0_5;
                d2z = (hSS - hS - hN + hNN).Meters() * Fraction.Of(0.125);
            }

            laplacian = CurvaturePerMeter.PerMeter(d2x + d2z);
            return;
        }

        // Outer-boundary fallback: pick nearest valid 2 m center, use exact one-sided 1/(2 m) differences where a neighbor is absent,
        // and linearly project elevation to the exact corner (cornerX, cornerZ).
        int gx = (uint)gxRight < (uint)w2 ? gxRight : gxLeft;
        int gz = (uint)gzDown < (uint)h2 ? gzDown : gzUp;
        if (!Valid(gx, gz))
        {
            if (Valid(gxLeft, gz)) gx = gxLeft;
            else if (Valid(gxRight, gz)) gx = gxRight;
            else if (Valid(gx, gzUp)) gz = gzUp;
            else if (Valid(gx, gzDown)) gz = gzDown;
            else if (Valid(gxLeft, gzUp)) { gx = gxLeft; gz = gzUp; }
            else if (Valid(gxRight, gzUp)) { gx = gxRight; gz = gzUp; }
            else if (Valid(gxLeft, gzDown)) { gx = gxLeft; gz = gzDown; }
            else if (Valid(gxRight, gzDown)) { gx = gxRight; gz = gzDown; }
        }

        Meter hCenter = At(gx, gz);
        bool okL = Valid(gx - 1, gz);
        bool okR = Valid(gx + 1, gz);
        bool okU = Valid(gx, gz - 1);
        bool okD = Valid(gx, gz + 1);
        Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
        Meter twoStep = step2 + step2;

        dxSlp = okL && okR
            ? (At(gx + 1, gz) - At(gx - 1, gz)) / twoStep
            : (okR ? (At(gx + 1, gz) - hCenter) / step2
                   : (okL ? (hCenter - At(gx - 1, gz)) / step2 : F0));
        dzSlp = okU && okD
            ? (At(gx, gz + 1) - At(gx, gz - 1)) / twoStep
            : (okD ? (At(gx, gz + 1) - hCenter) / step2
                   : (okU ? (hCenter - At(gx, gz - 1)) / step2 : F0));

        Fraction d2xB = okL && okR
            ? (At(gx + 1, gz) + At(gx - 1, gz) - (hCenter + hCenter)).Meters() * F0_25
            : F0;
        Fraction d2zB = okU && okD
            ? (At(gx, gz + 1) + At(gx, gz - 1) - (hCenter + hCenter)).Meters() * F0_25
            : F0;
        laplacian = CurvaturePerMeter.PerMeter(d2xB + d2zB);

        Meter centerX = gridOriginX + step2 * (Fraction.Of(gx) + F0_5);
        Meter centerZ = gridOriginZ + step2 * (Fraction.Of(gz) + F0_5);
        cornerElevAsl = hCenter + (cornerX - centerX) * dxSlp + (cornerZ - centerZ) * dzSlp;
    }

    private static void PopulateRegolithForL3Tiles(
        IReadOnlyList<(long Ix, long Iz)> tiles,
        RockiesGeologyField geology,
        Meter valleyDatumAslMeters,
        long originL3Ix,
        long originL3Iz,
        int w2,
        int h2,
        Meter[] elevAsl,
        bool[] hasElev,
        Meter[] regDepth,
        Meter[] d50)
    {
        const int cellsPerL3 = WorldGrid.L0PerL3Axis;
        Meter step6 = WorldGrid.L1Meters; // 6 m = 3 * 2 m (27 / 3 = 9 exact intervals per L3 cell)
        Meter l3SpanM = WorldGrid.L3Meters;
        Meter gridOriginX = WorldGrid.CoordMinMeters(WorldGridLevel.L3, originL3Ix);
        Meter gridOriginZ = WorldGrid.CoordMinMeters(WorldGridLevel.L3, originL3Iz);

        Parallel.For(0, tiles.Count, ti =>
        {
            (long ix, long iz) = tiles[ti];
            int bx = (int)((ix - originL3Ix) * cellsPerL3);
            int bz = (int)((iz - originL3Iz) * cellsPerL3);
            Meter x0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, ix);
            Meter z0 = WorldGrid.CoordMinMeters(WorldGridLevel.L3, iz);
            RockiesGeologyField.TileLithologyContext tileCtx = geology.CreateTileLithologyContext(
                x0, z0, x0 + l3SpanM, z0 + l3SpanM);

            var regCoarse = new Meter[10 * 10];
            var grainCoarse = new Meter[10 * 10];
            for (int cz = 0; cz <= 9; cz++)
            {
                int gzDown = bz + cz * 3;
                Meter wz = z0 + step6 * Fraction.Of(cz);
                for (int cx = 0; cx <= 9; cx++)
                {
                    int gxRight = bx + cx * 3;
                    Meter wx = x0 + step6 * Fraction.Of(cx);

                    SampleCornerTerrain(
                        elevAsl, hasElev, w2, h2, gridOriginX, gridOriginZ,
                        gxRight, gzDown, wx, wz,
                        out Meter cornerElevAsl, out Fraction dxSlp, out Fraction dzSlp, out CurvaturePerMeter lap);

                    Fraction slopeSq = dxSlp * dxSlp + dzSlp * dzSlp;
                    Fraction slopeMag = slopeSq.Sqrt();
                    Fraction northness = dzSlp / (slopeSq + NorthnessSlopeEpsilon).Sqrt();
                    Meter localElevM = cornerElevAsl - valleyDatumAslMeters;

                    geology.SampleTileGeologyFast(
                        tileCtx, wx, wz, localElevM, slopeMag, lap, northness,
                        out regCoarse[cz * 10 + cx], out grainCoarse[cz * 10 + cx]);
                }
            }

            for (int lz = 0; lz < cellsPerL3; lz++)
            {
                int cz0 = lz / 3;
                Fraction fz = (Fraction.Of(lz % 3) + F0_5) * Inv3;
                Fraction oneMinusFz = F1 - fz;
                int row = (bz + lz) * w2 + bx;
                for (int lx = 0; lx < cellsPerL3; lx++)
                {
                    int cx0 = lx / 3;
                    Fraction fx = (Fraction.Of(lx % 3) + F0_5) * Inv3;
                    int g = cz0 * 10 + cx0;
                    Meter rTop = regCoarse[g] + (regCoarse[g + 1] - regCoarse[g]) * fx;
                    Meter rBot = regCoarse[g + 10] + (regCoarse[g + 11] - regCoarse[g + 10]) * fx;
                    regDepth[row + lx] = rTop * oneMinusFz + rBot * fz;

                    Meter gTop = grainCoarse[g] + (grainCoarse[g + 1] - grainCoarse[g]) * fx;
                    Meter gBot = grainCoarse[g + 10] + (grainCoarse[g + 11] - grainCoarse[g + 10]) * fx;
                    d50[row + lx] = gTop * oneMinusFz + gBot * fz;
                }
            }
        });
    }

    /// <summary>Game water always starts on the carved interior. An uninitialized ecological
    /// page and a previously visited neighbor cannot select different hydrological histories.</summary>
    public static UnifiedBasinStaticGrid BuildRoutingGrid(TerrainField terrain, UnifiedSubBasinDescriptor basin)
    {
        var surface = terrain.StageBCoverage.GetWatershedSurface(basin);
        // Use the original survey descriptor for the terrain solve. Restrict
        // only sampling and edits, after all contributing pages are selected.
        var live = basin.ForPublicationIn(
            WorldGrid.ParentCoord(basin.PourPointL3Ix, LevelsL7ToL3),
            WorldGrid.ParentCoord(basin.PourPointL3Iz, LevelsL7ToL3));
        return AssembleRoutingGrid(live, terrain.ValleyDatumAslMeters, surface.ReadPage!);
    }

    public static UnifiedBasinStaticGrid AssembleRoutingGrid(
        UnifiedSubBasinDescriptor basin,
        Meter datumAslMeters,
        Func<long, long, UnifiedSubBasinId, StageBL3Container> readPage)
    {
        const int side = StageBL3Container.SideL0, pageSize = side * side;
        var interior = basin.InteriorL3Cells;
        int count = checked(interior.Length * pageSize);
        var elevation = new Meter[count];
        var cover = new Meter[count];
        var grain = new Meter[count];
        var detail = new RefinedBed[interior.Length];
        var blocks = new IReadOnlyList<RockDeposit>[interior.Length];
        Parallel.For(0, interior.Length, i =>
        {
            var (x, z) = interior[i];
            var page = readPage(x, z, basin.Id);
            if (page.L3X != x || page.L3Z != z)
                throw new InvalidOperationException("Routing surface does not match its survey page.");
            int start = i * pageSize;
            for (int j = 0; j < pageSize; ++j)
            {
                elevation[start + j] = datumAslMeters + page.SurfaceElevLocalMeters[j];
                cover[start + j] = page.RegolithDepthMeters[j];
                grain[start + j] = page.GrainD50Meters[j];
            }
            detail[i] = page.Columns;
            blocks[i] = page.Rocks;
        });

        var patches = new Dictionary<int, RefinedBedPatch>();
        for (int i = 0; i < interior.Length; ++i)
        {
            foreach (var pair in detail[i].Patches)
                patches.Add(i * pageSize + pair.Key, pair.Value);
        }

        Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
        Meter twoStep = step2 + step2;

        UnifiedCell2mStatic Sample(UnifiedBasinStaticGrid grid, int index)
        {
            int logical = grid.Logical(index), w = grid.GridWidth;
            int left = logical % w == 0 ? -1 : grid.Pack(logical - 1);
            int right = logical % w == w - 1 ? -1 : grid.Pack(logical + 1);
            Fraction Slope(int a, int b) => a >= 0 && b >= 0 ? (elevation[b] - elevation[a]) / twoStep :
                b >= 0 ? (elevation[b] - elevation[index]) / step2 :
                a >= 0 ? (elevation[index] - elevation[a]) / step2 : F0;
            return StaticCell(
                elevation[index], cover[index], grain[index],
                Slope(left, right), Slope(grid.Pack(logical - w), grid.Pack(logical + w)), inBasin: true);
        }
        return new UnifiedBasinStaticGrid(basin, new RefinedBed(patches), Sample)
        {
            SurfaceBlocks = new BlockPages(blocks)
        };
    }

    // The upload walks deposits in survey order. Hold only references to
    // the geological pages, even when the watershed spans millions of tags.
    private sealed class BlockPages : IReadOnlyList<GeologyBuriedBoulder>
    {
        private readonly IReadOnlyList<RockDeposit>[] _pages;
        private readonly int[] _ends;
        public int Count => _ends.Length == 0 ? 0 : _ends[_ends.Length - 1];

        public BlockPages(IReadOnlyList<RockDeposit>[] pages)
        {
            _pages = pages;
            _ends = new int[pages.Length];
            int total = 0;
            for (int i = 0; i < pages.Length; ++i)
                _ends[i] = total = checked(total + pages[i].Count);
        }

        public GeologyBuriedBoulder this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                int low = 0, high = _pages.Length - 1;
                while (low < high)
                {
                    int mid = (low + high) / 2;
                    if (_ends[mid] <= index) low = mid + 1;
                    else high = mid;
                }
                return _pages[low][index - (low == 0 ? 0 : _ends[low - 1])].Block;
            }
        }

        public IEnumerator<GeologyBuriedBoulder> GetEnumerator()
        {
            foreach (var page in _pages)
            foreach (var rock in page)
                yield return rock.Block;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static UnifiedBasinStaticGrid FinalizeStaticCellsFromElevationAndRegolith(
        UnifiedSubBasinDescriptor descriptor,
        Meter[] elevAsl,
        Meter[] regDepth,
        Meter[] d50,
        bool[] inBasinMask,
        bool[] hasElev,
        RefinedBed? columns = null)
    {
        int w2 = descriptor.GridWidth;
        int h2 = descriptor.GridHeight;
        int total2 = checked(w2 * h2);

        // Parallel 2 m surface normals and deterministic Front Range equilibrium canopy
        var cells = new UnifiedCell2mStatic[total2];
        Meter step2 = UnifiedWatershedConstants.CellSizeMeters;
        Meter twoStep = step2 + step2;
        Parallel.For(0, h2, gz =>
        {
            int row = gz * w2;
            bool hasUp = gz > 0;
            bool hasDown = gz < h2 - 1;
            for (int gx = 0; gx < w2; gx++)
            {
                int idx = row + gx;
                bool inB = inBasinMask[idx];
                if (!inB && !hasElev[idx])
                {
                    cells[idx] = new UnifiedCell2mStatic(
                        Meter.Zero, Meter.Zero,
                        F0, F1, F0,
                        F0, F1,
                        LeafAreaIndex.Zero, Meter.Zero, inBasin: false, d50Meters: Meter.Zero);
                    continue;
                }

                Meter hC = elevAsl[idx];

                // Exact 2 m central-difference surface normal (with one-sided fallback against unpopulated outside cells)
                bool okL = gx > 0 && hasElev[idx - 1];
                bool okR = gx < w2 - 1 && hasElev[idx + 1];
                Fraction gxSlp = okL && okR
                    ? (elevAsl[idx + 1] - elevAsl[idx - 1]) / twoStep
                    : (okR ? (elevAsl[idx + 1] - hC) / step2
                           : (okL ? (hC - elevAsl[idx - 1]) / step2 : F0));

                bool okU = hasUp && hasElev[idx - w2];
                bool okD = hasDown && hasElev[idx + w2];
                Fraction gzSlp = okU && okD
                    ? (elevAsl[idx + w2] - elevAsl[idx - w2]) / twoStep
                    : (okD ? (elevAsl[idx + w2] - hC) / step2
                           : (okU ? (hC - elevAsl[idx - w2]) / step2 : F0));

                cells[idx] = StaticCell(hC, regDepth[idx], d50[idx], gxSlp, gzSlp, inB);
            }
        });

        return new UnifiedBasinStaticGrid(descriptor, cells, columns);
    }

    private static UnifiedCell2mStatic StaticCell(
        Meter elevAslMeters,
        Meter regolithDepthMeters,
        Meter d50Meters,
        Fraction gxSlp,
        Fraction gzSlp,
        bool inBasin)
    {
        Fraction slopeMag = (gxSlp * gxSlp + gzSlp * gzSlp).Sqrt();
        Fraction invLen = F1 / (gxSlp * gxSlp + F1 + gzSlp * gzSlp).Sqrt();
        Fraction nx = -gxSlp * invLen;
        Fraction ny = invLen;
        Fraction nz = -gzSlp * invLen;

        Fraction treeElevGate =
            (F1 - ModelMath.SmoothStep(BaselineTreelineLowAslMeters.Meters(), BaselineTreelineHighAslMeters.Meters(), elevAslMeters.Meters()))
            * (BaselineMontaneBaseWeightFrac + BaselineMontaneGainFrac * ModelMath.SmoothStep(
                BaselineMontaneLowAslMeters.Meters(), BaselineMontaneHighAslMeters.Meters(), elevAslMeters.Meters()));
        Fraction slopeGate = F1 - ModelMath.SmoothStep(BaselineSteepSlopeStartFrac, BaselineSteepSlopeEndFrac, slopeMag);
        Fraction soilGate = ModelMath.SmoothStep(BaselineSoilCoverStartMeters.Meters(), BaselineSoilCoverFullMeters.Meters(), regolithDepthMeters.Meters());
        Fraction canopyCover = (treeElevGate * slopeGate * soilGate * BaselineMaxCanopyCoverFrac).Limit01();
        LeafAreaIndex laiVal = LeafAreaIndex.Of(canopyCover * BaselineFullCanopyLai.Index());
        Fraction snowPass = (F1 - canopyCover * BaselineSnowInterceptFrac).LimitTo(BaselineMinSnowPassFrac, F1);
        Meter rootDepthMeters = Meter.Min(regolithDepthMeters, BareGroundRootDepthMeters + CanopyRootDepthSpanMeters * canopyCover);

        return new UnifiedCell2mStatic(
            elevAslMeters,
            regolithDepthMeters,
            nx, ny, nz,
            canopyCover,
            snowPass,
            laiVal,
            rootDepthMeters,
            inBasin,
            d50Meters);
    }
}
