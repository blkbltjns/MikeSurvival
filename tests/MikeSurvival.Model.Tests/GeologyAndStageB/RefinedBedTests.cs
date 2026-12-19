using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class RefinedBedTests(ITestOutputHelper output)
{
    private static double ReintegrateStorageMeters(RefinedBedPatch patch, double headMeters, int blockCells)
    {
        double sumMeters = 0.0;
        for (int z = 0; z < patch.Side; z += blockCells)
        for (int x = 0; x < patch.Side; x += blockCells)
        {
            double bedSumMeters = 0.0;
            for (int v = z; v < z + blockCells; v++)
            for (int u = x; u < x + blockCells; u++)
                bedSumMeters += patch[v * patch.Side + u].SurfaceMeters.Meters().ToDisplayDouble();
            sumMeters += Math.Max(0.0, headMeters * blockCells * blockCells - bedSumMeters);
        }
        return sumMeters / (patch.Side * patch.Side);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void ExposedBedrock_DoesNotDevelopDeepSubcellPits()
    {
        using var terrain = TestTerrainCache.CreateWithCachedStageB(1337);
        var solved = terrain.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        double maxLocalPitDepthMeters = 0.0, maxDeviationMeters = 0.0, maxGradient = 0.0;
        int checkedColumns = 0, exposedColumns = 0;
        double maxBuriedPitMeters = 0.0;
        var diagnostics = Assert.IsType<StageBBedDiagnostics>(solved.BedDiagnostics);
        Meter maxFluvialCutBelowReceiverMeters = diagnostics.MaxFluvialUndershootMeters;

        foreach (var (index, patch) in solved.Columns.Patches)
        {
            int x = index % solved.GridWidth, z = index / solved.GridWidth;
            if (x == 0 || z == 0 || x >= solved.GridWidth - 1 || z >= solved.GridHeight - 1) continue;
            for (int i = 0; i < patch.Side * patch.Side; i++)
            {
                var column = patch[i];
                Meter rockElevMeters = solved.BedrockElevLocalMeters[index] + column.RockMeters;
                // Walk the outer ring on the finest lattice without biasing minBed by the parent mean.
                Meter? minNeighborBedMeters = null;
                foreach (var face in solved.Basin.OutletFaces)
                {
                    if (face.LogicalCell == index && face.ControlAslMeters is Meter sillAslMeters)
                    {
                        Meter localControlMeters = sillAslMeters - solved.ValleyDatumAslMeters;
                        minNeighborBedMeters = minNeighborBedMeters is Meter current
                            ? Meter.Min(current, localControlMeters)
                            : localControlMeters;
                    }
                }
                int span = 8 / patch.Side, left = (i % patch.Side) * span, top = (i / patch.Side) * span;
                for (int v = top - 1; v <= top + span; ++v)
                for (int u = left - 1; u <= left + span; ++u)
                {
                    if ((uint)(v - top) < span && (uint)(u - left) < span) continue;
                    int neighborIndex = index + (v >> 3) * solved.GridWidth + (u >> 3);
                    if (!solved.InBasinMask[neighborIndex]) continue;
                    Meter nearBedMeters = solved.BedrockElevLocalMeters[neighborIndex];
                    if (solved.Columns.Patches.TryGetValue(neighborIndex, out var adjacent))
                    {
                        int row = (v & 7) * adjacent.Side / 8;
                        int col = (u & 7) * adjacent.Side / 8;
                        nearBedMeters += adjacent[row * adjacent.Side + col].RockMeters;
                    }
                    minNeighborBedMeters = minNeighborBedMeters is Meter current
                        ? Meter.Min(current, nearBedMeters)
                        : nearBedMeters;
                }
                Assert.True(minNeighborBedMeters.HasValue, $"Column ({x},{z}) subcell {i} had no in-basin or outlet neighbor.");
                double pitMeters = (minNeighborBedMeters.Value - rockElevMeters).Meters().ToDisplayDouble();
                Meter coverMeters = solved.RegolithDepthMeters[index] + column.SoilMeters;
                if (coverMeters <= Meter.Zero)
                {
                    ++exposedColumns;
                    maxLocalPitDepthMeters = Math.Max(maxLocalPitDepthMeters, pitMeters);
                }
                else maxBuriedPitMeters = Math.Max(maxBuriedPitMeters, pitMeters);
                maxDeviationMeters = Math.Max(maxDeviationMeters, column.RockMeters.Abs().Meters().ToDisplayDouble());
                if (i % patch.Side > 0)
                    maxGradient = Math.Max(maxGradient, (column.SurfaceMeters - patch[i - 1].SurfaceMeters).Abs().Meters().ToDisplayDouble() * patch.Side / 2.0);
                if (i >= patch.Side)
                    maxGradient = Math.Max(maxGradient, (column.SurfaceMeters - patch[i - patch.Side].SurfaceMeters).Abs().Meters().ToDisplayDouble() * patch.Side / 2.0);
                checkedColumns++;
            }
        }
        output.WriteLine($"Examined {checkedColumns} columns, maximum local pit {maxLocalPitDepthMeters} m, departure {maxDeviationMeters} m, gradient {maxGradient}.");
        output.WriteLine($"Exposed {exposedColumns}, maximum buried rock depression {maxBuriedPitMeters:R} m, parent-mean deficit {diagnostics.MaxParentMeanDeficitMeters}, " +
            $"fluvial undershoot at commit {maxFluvialCutBelowReceiverMeters} m.");
        Assert.True(exposedColumns > 0);
        // Weathering produces soil and can lower buried bedrock independently of flow.
        // Check the hydraulic limit during the cut, the physical bare-weathering bound,
        // and the final exposed surface against all possible receivers.
        Meter maxPossibleBareWeatheringMeters = StageBPhysicsConstants.BareProductionPerStepMeters
            * Fraction.Of(StageBPhysicsConstants.WeatheringSteps);
        Assert.True(diagnostics.WeatheringAtDeepestExposedPitMeters <= maxPossibleBareWeatheringMeters + Meter.Create(1e-6),
            $"Weathering pit bound ({diagnostics.WeatheringAtDeepestExposedPitMeters}) exceeded total bare weathering ({maxPossibleBareWeatheringMeters}).");
        Assert.True(maxFluvialCutBelowReceiverMeters <= Meter.Create(0.001));
        Assert.True(diagnostics.MaxPitBeforeWeatheringMeters <= Meter.Create(0.001));
        Assert.InRange(maxLocalPitDepthMeters, 0.0, 0.001 + diagnostics.WeatheringAtDeepestExposedPitMeters.Meters().ToDisplayDouble());
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void ChannelColumns_RestrictToParentBudgets_AndSurvivePaging()
    {
        using var gpu = new MikeSurvival.GpuCompute.GpuStageBCompute();
        using var terrain = new TerrainField(20260412);
        terrain.AttachStageBCompute(gpu);
        var pages = terrain.StageBCoverage;
        var solved = pages.GetOrSolveBasinAt(Meter.Create(388), Meter.Create(256));
        var bank = gpu.LastBankExchange;
        output.WriteLine($"Resolved bank fluxes {bank}");
        Assert.True(bank.CoarseInterfaceTransfers > 0);
        Assert.True(bank.EqualResolutionTransfers > 0);
        Assert.True(bank.MixedResolutionTransfers > 0);
        Assert.InRange(bank.MaxVolumeErrorM3, 0f, 1e-5f);
        Assert.InRange(bank.MaxParentErrorMeters, 0f, 1e-5f);
        int mediumPatchCount = 0, finePatchCount = 0, pageCheckCount = 0;
        double maxRockErrorMeters = 0.0, maxSoilErrorMeters = 0.0, reliefMeters = 0.0, pointErrorMeters = 0.0;
        double rockReliefMeters = 0.0, soilReliefMeters = 0.0;
        double[] wetVolumesM3 = new double[4];
        foreach (var (index, patch) in solved.Columns.Patches)
        {
            if (patch.Side == 4) mediumPatchCount++; else finePatchCount++;
            double rockSumMeters = 0.0, soilSumMeters = 0.0;
            int subcellCount = patch.Side * patch.Side;
            for (int i = 0; i < subcellCount; i++)
            {
                var column = patch[i];
                rockSumMeters += column.RockMeters.Meters().ToDisplayDouble();
                soilSumMeters += column.SoilMeters.Meters().ToDisplayDouble();
                Assert.True((solved.RegolithDepthMeters[index] + column.SoilMeters).Meters() >= Fraction.Zero);
                reliefMeters = Math.Max(reliefMeters, column.SurfaceMeters.Abs().Meters().ToDisplayDouble());
                rockReliefMeters = Math.Max(rockReliefMeters, column.RockMeters.Abs().Meters().ToDisplayDouble());
                soilReliefMeters = Math.Max(soilReliefMeters, column.SoilMeters.Abs().Meters().ToDisplayDouble());
            }
            if (patch.Side == 8)
            {
                const double headMeters = 0.0; // Experimental waterline at mean parent bed.
                for (int level = 0; level < 4; level++)
                {
                    double depthMeters = ReintegrateStorageMeters(patch, headMeters, 8 >> level);
                    wetVolumesM3[level] += 4.0 * depthMeters;
                    if (level == 3)
                        Assert.InRange(Math.Abs(depthMeters - patch.StorageDepthMeters(Meter.Zero, Meter.Zero).Meters().ToDisplayDouble()), 0.0, 1e-6);
                }
            }
            maxRockErrorMeters = Math.Max(maxRockErrorMeters, Math.Abs(rockSumMeters) / subcellCount);
            maxSoilErrorMeters = Math.Max(maxSoilErrorMeters, Math.Abs(soilSumMeters) / subcellCount);
            int ix = index % solved.GridWidth, iz = index / solved.GridWidth;
            if (ix <= 0 || iz <= 0 || ix >= solved.GridWidth - 1 || iz >= solved.GridHeight - 1
                || !solved.InBasinMask[index + 1] || !solved.InBasinMask[index + solved.GridWidth]
                || !solved.InBasinMask[index + solved.GridWidth + 1]) continue;
            long l3x0 = solved.Basin.OriginL3Ix + ix / StageBL3Container.SideL0;
            long l3x1 = solved.Basin.OriginL3Ix + (ix + 1) / StageBL3Container.SideL0;
            long l3z0 = solved.Basin.OriginL3Iz + iz / StageBL3Container.SideL0;
            long l3z1 = solved.Basin.OriginL3Iz + (iz + 1) / StageBL3Container.SideL0;
            if (!StageBCoverageManager.OwnsPublicPage(solved.Basin, l3x0, l3z0)
                || !StageBCoverageManager.OwnsPublicPage(solved.Basin, l3x1, l3z0)
                || !StageBCoverageManager.OwnsPublicPage(solved.Basin, l3x0, l3z1)
                || !StageBCoverageManager.OwnsPublicPage(solved.Basin, l3x1, l3z1))
                continue;
            Meter cx = solved.Basin.CellCenterWorldXMeters(ix);
            Meter cz = solved.Basin.CellCenterWorldZMeters(iz);
            foreach ((double ox, double oz) in new[] { (0.375, 0.625), (0.9375, 0.9375) })
            {
                Meter x = cx + Meter.Create(ox);
                Meter z = cz + Meter.Create(oz);
                Meter direct = solved.SampleElevationLocalMeters(x, z);
                Meter paged = pages.SampleElevationLocalMeters(x, z);
                pages.SampleGeologyState(x, z, out var regolith, out var bedrock, out _, out _, out _);
                pointErrorMeters = Math.Max(pointErrorMeters, (direct - paged).Abs().Meters().ToDisplayDouble());
                Assert.Equal(direct, regolith + bedrock);
            }
            pageCheckCount++;
        }
        output.WriteLine($"Refined patches at 0.5m={mediumPatchCount}, at 0.25m={finePatchCount}, max departure={reliefMeters:F4}m, " +
            $"rock error={maxRockErrorMeters:E3}m, soil error={maxSoilErrorMeters:E3}m, {pageCheckCount} page checks max error={pointErrorMeters:E3}m.");
        output.WriteLine($"Peak rock deviation {rockReliefMeters:F4}m, soil deviation {soilReliefMeters:F4}m.");
        output.WriteLine($"Wet volumes on fine patches (2, 1, 0.5, 0.25 m) in m^3: {string.Join(", ", wetVolumesM3)}");
        Assert.True(wetVolumesM3[0] < wetVolumesM3[3]);
        for (int level = 1; level < wetVolumesM3.Length; level++)
            Assert.True(wetVolumesM3[level - 1] <= wetVolumesM3[level] + 1e-8);
        Assert.True(finePatchCount > 0 && mediumPatchCount > 0 && pageCheckCount > 0);
        Assert.True(reliefMeters > 0.001, "Resolved erosion should vary across the channel by more than a millimeter.");
        Assert.InRange(maxRockErrorMeters, 0.0, 1e-5);
        Assert.InRange(maxSoilErrorMeters, 0.0, 1e-5);
        Assert.InRange(pointErrorMeters, 0.0, 1e-6);
    }
}

public sealed class RefinedBedStencilTests
{
    private static RefinedBedPatch? BuildPlanarPatch(int side, double ax, double bz, double arx, double brz)
    {
        if (side == 1) return null;
        var cols = new BedDeparture[side * side];
        for (int kz = 0; kz < side; kz++)
        for (int kx = 0; kx < side; kx++)
        {
            double dx = (kx + 0.5) / side - 0.5;
            double dz = (kz + 0.5) / side - 0.5;
            double surfMeters = ax * dx + bz * dz;
            double soilMeters = arx * dx + brz * dz;
            cols[kz * side + kx] = new BedDeparture(Meter.Create(surfMeters - soilMeters), Meter.Create(soilMeters));
        }
        return new RefinedBedPatch(side, cols);
    }

    private static RefinedBedPatch BuildAsymmetricZeroMeanPatch(int side, int seedOffset)
    {
        var cols = new BedDeparture[side * side];
        double rockSumMeters = 0.0, soilSumMeters = 0.0;
        for (int kz = 0; kz < side; kz++)
        for (int kx = 0; kx < side; kx++)
        {
            double rockMeters = Math.Sin((kx + 1) * 0.71 + seedOffset) * 0.45 + (kz - kx * 0.6) * 0.11;
            double soilMeters = Math.Cos((kz + 2) * 0.53 + seedOffset) * 0.25 + (kx * 0.4 - kz) * 0.05;
            rockSumMeters += rockMeters;
            soilSumMeters += soilMeters;
            cols[kz * side + kx] = new BedDeparture(Meter.Create(rockMeters), Meter.Create(soilMeters));
        }
        double rockMeanMeters = rockSumMeters / cols.Length;
        double soilMeanMeters = soilSumMeters / cols.Length;
        for (int i = 0; i < cols.Length; i++)
            cols[i] = new BedDeparture(
                cols[i].RockMeters - Meter.Create(rockMeanMeters),
                cols[i].SoilMeters - Meter.Create(soilMeanMeters));
        return new RefinedBedPatch(side, cols);
    }

    private static RefinedBedPatch? TransformPatch(RefinedBedPatch? patch, Func<int, int, int, (int x, int z)> mapCoords)
    {
        if (patch is null) return null;
        int n = patch.Side;
        var cols = new BedDeparture[n * n];
        for (int z = 0; z < n; z++)
        for (int x = 0; x < n; x++)
        {
            (int nx, int nz) = mapCoords(x, z, n);
            cols[nz * n + nx] = patch[z * n + x];
        }
        return new RefinedBedPatch(n, cols);
    }

    private static RefinedBedPatch? FlipX(RefinedBedPatch? p) => TransformPatch(p, (x, z, n) => (n - 1 - x, z));
    private static RefinedBedPatch? FlipZ(RefinedBedPatch? p) => TransformPatch(p, (x, z, n) => (x, n - 1 - z));
    private static RefinedBedPatch? Transpose(RefinedBedPatch? p) => TransformPatch(p, (x, z, _) => (z, x));
    private static RefinedBedPatch? Rotate90Cw(RefinedBedPatch? p) => TransformPatch(p, (x, z, n) => (n - 1 - z, x));

    [Fact]
    public void CreateStencil_ReproducesPlanarFieldExactlyAcrossAll81ResolutionCombinations()
    {
        int[] sides = [1, 4, 8];
        double[] coords = [0.0, 0.0625, 0.125, 0.25, 0.375, 0.4375, 0.46875, 0.5, 0.53125, 0.625, 0.75, 0.875, 1.0];
        const double ax = 3.7, bz = -2.3, c = 120.5;
        const double arx = 0.25, brz = -0.15, cr = 2.0;
        Meter s00 = Meter.Create(c), s10 = Meter.Create(ax + c), s01 = Meter.Create(bz + c), s11 = Meter.Create(ax + bz + c);
        Meter r00 = Meter.Create(cr), r10 = Meter.Create(arx + cr), r01 = Meter.Create(brz + cr), r11 = Meter.Create(arx + brz + cr);
        Meter minSeaMeters = Meter.Create(-500.0);

        foreach (int r0 in sides)
        foreach (int r1 in sides)
        foreach (int r2 in sides)
        foreach (int r3 in sides)
        {
            var p00 = BuildPlanarPatch(r0, ax, bz, arx, brz);
            var p10 = BuildPlanarPatch(r1, ax, bz, arx, brz);
            var p01 = BuildPlanarPatch(r2, ax, bz, arx, brz);
            var p11 = BuildPlanarPatch(r3, ax, bz, arx, brz);

            foreach (double tz in coords)
            foreach (double tx in coords)
            {
                var st = RefinedBed.CreateStencil(p00, p10, p01, p11, Fraction.Of(tx), Fraction.Of(tz));
                double weightSum = (st.A00 + st.A10 + st.A01 + st.A11).ToDisplayDouble();
                Assert.InRange(Math.Abs(weightSum - 1.0), 0.0, 1e-12);

                double surfMeters = st.SampleSurface(s00, s10, s01, s11, minSeaMeters).Meters().ToDisplayDouble();
                double expectedSurfMeters = ax * tx + bz * tz + c;
                Assert.InRange(Math.Abs(surfMeters - expectedSurfMeters), 0.0, 1e-11);

                double regMeters = st.SampleRegolith(r00, r10, r01, r11).Meters().ToDisplayDouble();
                double expectedRegMeters = arx * tx + brz * tz + cr;
                Assert.InRange(Math.Abs(regMeters - expectedRegMeters), 0.0, 1e-11);
            }
        }
    }

    private static void AssertSymmetry(
        RefinedBedStencil transformed,
        Fraction expectedA00, Fraction expectedA10, Fraction expectedA01, Fraction expectedA11,
        (Meter S00, Meter S10, Meter S01, Meter S11) surfCorners,
        (Meter R00, Meter R10, Meter R01, Meter R11) regCorners,
        (Meter C00, Meter C10, Meter C01, Meter C11) carveCorners,
        Meter minSeaMeters,
        Meter expectedSurf, Meter expectedReg, Meter expectedCarve)
    {
        Assert.InRange(Math.Abs((transformed.A00 - expectedA00).ToDisplayDouble()), 0.0, 1e-12);
        Assert.InRange(Math.Abs((transformed.A10 - expectedA10).ToDisplayDouble()), 0.0, 1e-12);
        Assert.InRange(Math.Abs((transformed.A01 - expectedA01).ToDisplayDouble()), 0.0, 1e-12);
        Assert.InRange(Math.Abs((transformed.A11 - expectedA11).ToDisplayDouble()), 0.0, 1e-12);
        Assert.InRange((transformed.SampleSurface(surfCorners.S00, surfCorners.S10, surfCorners.S01, surfCorners.S11, minSeaMeters) - expectedSurf).Abs().Meters().ToDisplayDouble(), 0.0, 1e-12);
        Assert.InRange((transformed.SampleRegolith(regCorners.R00, regCorners.R10, regCorners.R01, regCorners.R11) - expectedReg).Abs().Meters().ToDisplayDouble(), 0.0, 1e-12);
        Assert.InRange((transformed.SampleBedCarve(carveCorners.C00, carveCorners.C10, carveCorners.C01, carveCorners.C11) - expectedCarve).Abs().Meters().ToDisplayDouble(), 0.0, 1e-12);
    }

    [Fact]
    public void CreateStencil_PreservesExactRotationAndReflectionSymmetryOnMixedResolutions()
    {
        var p00 = BuildAsymmetricZeroMeanPatch(8, 1);
        RefinedBedPatch? p10 = null;
        var p01 = BuildAsymmetricZeroMeanPatch(4, 2);
        RefinedBedPatch? p11 = null;

        Meter s00 = Meter.Create(101.2), s10 = Meter.Create(98.4), s01 = Meter.Create(103.7), s11 = Meter.Create(95.1);
        Meter r00 = Meter.Create(1.4), r10 = Meter.Create(0.9), r01 = Meter.Create(1.8), r11 = Meter.Create(0.7);
        Meter c00 = Meter.Create(0.2), c10 = Meter.Create(1.1), c01 = Meter.Create(0.5), c11 = Meter.Create(2.3);
        Meter minSeaMeters = Meter.Create(-500.0);

        double[] pts = [0.0, 0.125, 0.375, 0.4375, 0.46875, 0.5, 0.53125, 0.75, 1.0];
        foreach (double tz in pts)
        foreach (double tx in pts)
        {
            var st = RefinedBed.CreateStencil(p00, p10, p01, p11, Fraction.Of(tx), Fraction.Of(tz));
            Meter surf = st.SampleSurface(s00, s10, s01, s11, minSeaMeters);
            Meter reg = st.SampleRegolith(r00, r10, r01, r11);
            Meter carve = st.SampleBedCarve(c00, c10, c01, c11);

            // X-reflection: (x -> 1 - x)
            AssertSymmetry(
                RefinedBed.CreateStencil(FlipX(p10), FlipX(p00), FlipX(p11), FlipX(p01), Fraction.Of(1.0 - tx), Fraction.Of(tz)),
                st.A10, st.A00, st.A11, st.A01,
                (s10, s00, s11, s01), (r10, r00, r11, r01), (c10, c00, c11, c01),
                minSeaMeters, surf, reg, carve);

            // Z-reflection: (z -> 1 - z)
            AssertSymmetry(
                RefinedBed.CreateStencil(FlipZ(p01), FlipZ(p11), FlipZ(p00), FlipZ(p10), Fraction.Of(tx), Fraction.Of(1.0 - tz)),
                st.A01, st.A11, st.A00, st.A10,
                (s01, s11, s00, s10), (r01, r11, r00, r10), (c01, c11, c00, c10),
                minSeaMeters, surf, reg, carve);

            // Transpose (8,1,4,1) <-> (8,4,1,1): (x, z) -> (z, x)
            AssertSymmetry(
                RefinedBed.CreateStencil(Transpose(p00), Transpose(p01), Transpose(p10), Transpose(p11), Fraction.Of(tz), Fraction.Of(tx)),
                st.A00, st.A01, st.A10, st.A11,
                (s00, s01, s10, s11), (r00, r01, r10, r11), (c00, c01, c10, c11),
                minSeaMeters, surf, reg, carve);

            // 90-degree CW rotation: (x, z) -> (1 - z, x), mapping (p00,p10,p01,p11) -> (p01,p00,p11,p10)
            AssertSymmetry(
                RefinedBed.CreateStencil(Rotate90Cw(p01), Rotate90Cw(p00), Rotate90Cw(p11), Rotate90Cw(p10), Fraction.Of(1.0 - tz), Fraction.Of(tx)),
                st.A01, st.A00, st.A11, st.A10,
                (s01, s00, s11, s10), (r01, r00, r11, r10), (c01, c00, c11, c10),
                minSeaMeters, surf, reg, carve);
        }
    }

    [Fact]
    public void CreateStencil_HasZeroSpuriousRidgeOrDitchOvershootAtFlatBankChannelBorder()
    {
        static RefinedBedPatch BuildIncisedChannelPatch(int side)
        {
            var cols = new BedDeparture[side * side];
            for (int kz = 0; kz < side; kz++)
            for (int kx = 0; kx < side; kx++)
            {
                // Bank-facing quarter at 100.0 m (+4.0 m), mid-slope at 96.0 m (0.0 m), channel bottom half at 94.0 m (-2.0 m) -> zero mean.
                double departureMeters = kx < side / 4 ? 4.0 : (kx < side / 2 ? 0.0 : -2.0);
                cols[kz * side + kx] = new BedDeparture(Meter.Create(departureMeters), Meter.Zero);
            }
            return new RefinedBedPatch(side, cols);
        }

        Meter bankElevMeters = Meter.Create(100.0);
        Meter channelMeanMeters = Meter.Create(96.0);
        Meter minSeaMeters = Meter.Create(-500.0);
        double[] samples = [0.0, 0.125, 0.25, 0.375, 0.4375, 0.46875, 0.5, 0.53125, 0.5625, 0.625, 0.75, 0.875, 1.0];

        foreach (int side in new[] { 4, 8 })
        {
            RefinedBedPatch channelX = BuildIncisedChannelPatch(side);
            RefinedBedPatch? channelZ = Transpose(channelX);

            // E-W bank (flat 100 m on left, incised 96 m channel with 100 m left bank edge on right)
            foreach (double tz in samples)
            foreach (double tx in samples)
            {
                var st = RefinedBed.CreateStencil(null, channelX, null, channelX, Fraction.Of(tx), Fraction.Of(tz));
                double surfMeters = st.SampleSurface(bankElevMeters, channelMeanMeters, bankElevMeters, channelMeanMeters, minSeaMeters).Meters().ToDisplayDouble();
                Assert.InRange(surfMeters, 94.0 - 1e-11, 100.0 + 1e-11);
                if (tx == 0.0) Assert.InRange(Math.Abs(surfMeters - 100.0), 0.0, 1e-12);
            }

            // N-S bank (flat 100 m on north, incised 96 m channel on south)
            foreach (double tz in samples)
            foreach (double tx in samples)
            {
                var st = RefinedBed.CreateStencil(null, null, channelZ, channelZ, Fraction.Of(tx), Fraction.Of(tz));
                double surfMeters = st.SampleSurface(bankElevMeters, bankElevMeters, channelMeanMeters, channelMeanMeters, minSeaMeters).Meters().ToDisplayDouble();
                Assert.InRange(surfMeters, 94.0 - 1e-11, 100.0 + 1e-11);
                if (tz == 0.0) Assert.InRange(Math.Abs(surfMeters - 100.0), 0.0, 1e-12);
            }
        }
    }

    [Fact]
    public void CreateStencil_IsC0ContinuousAcrossAllFourBoundariesAtMixedResolutions()
    {
        int[] gridSides = [1, 8, 4, 1];
        var patches = new RefinedBedPatch?[4, 4];
        var surfMeans = new Meter[4, 4];
        var regMeans = new Meter[4, 4];
        var carveMeans = new Meter[4, 4];

        for (int gz = 0; gz < 4; gz++)
        for (int gx = 0; gx < 4; gx++)
        {
            int side = gridSides[(gx + gz * 2) % gridSides.Length];
            patches[gx, gz] = side == 1 ? null : BuildAsymmetricZeroMeanPatch(side, gx * 7 + gz * 13);
            surfMeans[gx, gz] = Meter.Create(100.0 + gx * 2.1 - gz * 1.4 + 0.3 * ((gx ^ gz) & 1));
            regMeans[gx, gz] = Meter.Create(1.5 + 0.2 * gx + 0.15 * gz);
            carveMeans[gx, gz] = Meter.Create(0.2 + 0.4 * ((gx + gz) % 3));
        }

        Meter minSeaMeters = Meter.Create(-500.0);
        RefinedBedStencil StencilAt(int cx, int cz, double tx, double tz) => RefinedBed.CreateStencil(
            patches[cx, cz], patches[cx + 1, cz], patches[cx, cz + 1], patches[cx + 1, cz + 1],
            Fraction.Of(tx), Fraction.Of(tz));

        void AssertSameSample(RefinedBedStencil a, int ax, int az, RefinedBedStencil b, int bx, int bz)
        {
            Meter sa = a.SampleSurface(surfMeans[ax, az], surfMeans[ax + 1, az], surfMeans[ax, az + 1], surfMeans[ax + 1, az + 1], minSeaMeters);
            Meter sb = b.SampleSurface(surfMeans[bx, bz], surfMeans[bx + 1, bz], surfMeans[bx, bz + 1], surfMeans[bx + 1, bz + 1], minSeaMeters);
            Meter ra = a.SampleRegolith(regMeans[ax, az], regMeans[ax + 1, az], regMeans[ax, az + 1], regMeans[ax + 1, az + 1]);
            Meter rb = b.SampleRegolith(regMeans[bx, bz], regMeans[bx + 1, bz], regMeans[bx, bz + 1], regMeans[bx + 1, bz + 1]);
            Meter ca = a.SampleBedCarve(carveMeans[ax, az], carveMeans[ax + 1, az], carveMeans[ax, az + 1], carveMeans[ax + 1, az + 1]);
            Meter cb = b.SampleBedCarve(carveMeans[bx, bz], carveMeans[bx + 1, bz], carveMeans[bx, bz + 1], carveMeans[bx + 1, bz + 1]);
            Assert.InRange((sa - sb).Abs().Meters().ToDisplayDouble(), 0.0, 1e-12);
            Assert.InRange((ra - rb).Abs().Meters().ToDisplayDouble(), 0.0, 1e-12);
            Assert.InRange((ca - cb).Abs().Meters().ToDisplayDouble(), 0.0, 1e-12);
        }

        for (int cz = 0; cz < 3; cz++)
        for (int cx = 0; cx < 3; cx++)
        {
            for (int i = 0; i <= 16; i++)
            {
                double t = i / 16.0;
                if (cx > 0)
                    AssertSameSample(StencilAt(cx, cz, 0.0, t), cx, cz, StencilAt(cx - 1, cz, 1.0, t), cx - 1, cz);
                if (cx < 2)
                    AssertSameSample(StencilAt(cx, cz, 1.0, t), cx, cz, StencilAt(cx + 1, cz, 0.0, t), cx + 1, cz);
                if (cz > 0)
                    AssertSameSample(StencilAt(cx, cz, t, 0.0), cx, cz, StencilAt(cx, cz - 1, t, 1.0), cx, cz - 1);
                if (cz < 2)
                    AssertSameSample(StencilAt(cx, cz, t, 1.0), cx, cz, StencilAt(cx, cz + 1, t, 0.0), cx, cz + 1);
            }
        }
    }

    [Fact]
    public void CreateStencil_ReproducesDiscreteColumnCentersPreservesParentMeanAndClampsSubMicronRegolith()
    {
        Meter sCenter = Meter.Create(42.5);
        Meter rCenter = Meter.Create(1.5);
        Meter minSeaMeters = Meter.Create(-500.0);

        foreach (int side in new[] { 4, 8 })
        foreach (int neighborSide in new[] { 1, side })
        {
            RefinedBedPatch center = BuildAsymmetricZeroMeanPatch(side, 5);
            RefinedBedPatch? neighborPatch = neighborSide == 1 ? null : BuildAsymmetricZeroMeanPatch(neighborSide, 9);

            double surfSumMeters = 0.0, regSumMeters = 0.0;
            for (int kz = 0; kz < side; kz++)
            for (int kx = 0; kx < side; kx++)
            {
                double dx = (kx + 0.5) / side - 0.5;
                double dz = (kz + 0.5) / side - 0.5;
                RefinedBedPatch? p00, p10, p01, p11;
                Meter s00, s10, s01, s11, r00, r10, r01, r11;
                double tx, tz;
                if (dx >= 0 && dz >= 0)
                {
                    (p00, p10, p01, p11) = (center, neighborPatch, neighborPatch, neighborPatch);
                    (s00, s10, s01, s11) = (sCenter, Meter.Create(44.0), Meter.Create(41.0), Meter.Create(43.0));
                    (r00, r10, r01, r11) = (rCenter, Meter.Create(1.2), Meter.Create(1.8), Meter.Create(1.1));
                    (tx, tz) = (dx, dz);
                }
                else if (dx < 0 && dz >= 0)
                {
                    (p00, p10, p01, p11) = (neighborPatch, center, neighborPatch, neighborPatch);
                    (s00, s10, s01, s11) = (Meter.Create(40.0), sCenter, Meter.Create(41.0), Meter.Create(43.0));
                    (r00, r10, r01, r11) = (Meter.Create(1.1), rCenter, Meter.Create(1.8), Meter.Create(1.2));
                    (tx, tz) = (1.0 + dx, dz);
                }
                else if (dx >= 0 && dz < 0)
                {
                    (p00, p10, p01, p11) = (neighborPatch, neighborPatch, center, neighborPatch);
                    (s00, s10, s01, s11) = (Meter.Create(40.0), Meter.Create(44.0), sCenter, Meter.Create(43.0));
                    (r00, r10, r01, r11) = (Meter.Create(1.1), Meter.Create(1.2), rCenter, Meter.Create(1.8));
                    (tx, tz) = (dx, 1.0 + dz);
                }
                else
                {
                    (p00, p10, p01, p11) = (neighborPatch, neighborPatch, neighborPatch, center);
                    (s00, s10, s01, s11) = (Meter.Create(40.0), Meter.Create(44.0), Meter.Create(41.0), sCenter);
                    (r00, r10, r01, r11) = (Meter.Create(1.1), Meter.Create(1.2), Meter.Create(1.8), rCenter);
                    (tx, tz) = (1.0 + dx, 1.0 + dz);
                }

                var st = RefinedBed.CreateStencil(p00, p10, p01, p11, Fraction.Of(tx), Fraction.Of(tz));
                BedDeparture col = center[kz * side + kx];
                double surfMeters = st.SampleSurface(s00, s10, s01, s11, minSeaMeters).Meters().ToDisplayDouble();
                double regMeters = st.SampleRegolith(r00, r10, r01, r11).Meters().ToDisplayDouble();
                Assert.InRange(Math.Abs(surfMeters - (sCenter + col.SurfaceMeters).Meters().ToDisplayDouble()), 0.0, 1e-12);
                Assert.InRange(Math.Abs(regMeters - (rCenter + col.SoilMeters).Meters().ToDisplayDouble()), 0.0, 1e-12);
                surfSumMeters += surfMeters;
                regSumMeters += regMeters;
            }

            int count = side * side;
            Assert.InRange(Math.Abs(surfSumMeters / count - sCenter.Meters().ToDisplayDouble()), 0.0, 1e-12);
            Assert.InRange(Math.Abs(regSumMeters / count - rCenter.Meters().ToDisplayDouble()), 0.0, 1e-12);
        }

        // Exact unrounded sub-micrometer regolith non-negativity across mixed resolutions and thin oscillating cover.
        var microCols = new BedDeparture[64];
        for (int i = 0; i < 64; i++)
            microCols[i] = new BedDeparture(Meter.Zero, Meter.Create(((i & 1) == 0 ? 1 : -1) * 5e-7));
        var microPatch = new RefinedBedPatch(8, microCols);
        var neighborAsymmetricPatch = BuildAsymmetricZeroMeanPatch(4, 3);
        Meter rA = Meter.Create(1e-7), rB = Meter.Zero, rC = Meter.Create(5e-8), rD = Meter.Create(2e-7);
        double maxMicroMeters = 0.0;
        for (int iz = 0; iz <= 16; iz++)
        for (int ix = 0; ix <= 16; ix++)
        {
            var st = RefinedBed.CreateStencil(microPatch, null, neighborAsymmetricPatch, microPatch,
                Fraction.Of(ix / 16.0), Fraction.Of(iz / 16.0));
            Meter reg = st.SampleRegolith(rA, rB, rC, rD);
            Assert.True(reg.IsFinite());
            Assert.True(reg.Meters() >= Fraction.Zero, $"Regolith dipped negative: {reg.Meters().ToDisplayDouble():E3} m");
            maxMicroMeters = Math.Max(maxMicroMeters, reg.Meters().ToDisplayDouble());
        }
        Assert.True(maxMicroMeters > 0.0);
    }
}
