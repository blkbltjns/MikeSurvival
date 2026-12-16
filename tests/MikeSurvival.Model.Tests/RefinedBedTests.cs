using Xunit.Abstractions;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class RefinedBedTests(ITestOutputHelper output)
{
    private static double ReintegrateStorage(RefinedBedPatch patch, double head, int block)
    {
        double sum = 0;
        for (int z = 0; z < patch.Side; z += block)
        for (int x = 0; x < patch.Side; x += block)
        {
            double bedSum = 0;
            for (int v = z; v < z + block; v++)
            for (int u = x; u < x + block; u++)
                bedSum += patch[v * patch.Side + u].SurfaceMeters.Meters().ToDisplayDouble();
            sum += Math.Max(0, head * block * block - bedSum);
        }
        return sum / (patch.Side * patch.Side);
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void ExposedBedrock_DoesNotDevelopDeepSubcellPits()
    {
        using var terrain = TestTerrainCache.CreateWithCachedStageB(1337);
        var solved = terrain.LocalFluvialErosion.StageBCoverage.GetOrSolveBasinAt(Meter.Zero, Meter.Zero);
        double maxLocalPitDepth = 0, maxDeviation = 0, maxGradient = 0;
        int checkedColumns = 0, exposed = 0;
        double maxBuriedPit = 0;
        var diagnostics = Assert.IsType<StageBBedDiagnostics>(solved.BedDiagnostics);
        var maxFluvialCutBelowReceiver = diagnostics.MaxFluvialUndershootMeters;
        foreach (var (index, patch) in solved.Columns.Patches)
        {
            int x = index % solved.GridWidth, z = index / solved.GridWidth;
            if (x == 0 || z == 0 || x >= solved.GridWidth - 1 || z >= solved.GridHeight - 1) continue;
            for (int i = 0; i < patch.Side * patch.Side; i++)
            {
                var column = patch[i];
                var rock = solved.BedrockElevLocalMeters[index] + column.RockMeters;
                // Walk the outer ring on the finest lattice. This tests the
                // actual serialized rock footprints independent of GPU layout.
                Meter minBed = solved.BedrockElevLocalMeters[index];
                if (x == solved.Basin.PourPointCellX && z == solved.Basin.PourPointCellZ
                    && solved.Basin.OutletControlAslMeters is Meter control)
                    minBed = Meter.Min(minBed,control-solved.ValleyDatumAslMeters);
                int span = 8 / patch.Side, left = (i % patch.Side)*span, top = (i / patch.Side)*span;
                for (int v = top-1; v <= top+span; ++v)
                for (int u = left-1; u <= left+span; ++u)
                {
                    if ((uint)(v-top)<span && (uint)(u-left)<span) continue;
                    int neighbor = index + (v>>3)*solved.GridWidth + (u>>3);
                    if (!solved.InBasinMask[neighbor]) continue;
                    Meter near = solved.BedrockElevLocalMeters[neighbor];
                    if (solved.Columns.Patches.TryGetValue(neighbor, out var adjacent))
                    {
                        int row = (v&7)*adjacent.Side/8;
                        int col = (u&7)*adjacent.Side/8;
                        near += adjacent[row*adjacent.Side+col].RockMeters;
                    }
                    minBed = Meter.Min(minBed,near);
                }
                double pit = (minBed - rock).Meters().ToDisplayDouble();
                Meter cover = solved.RegolithDepthMeters[index] + column.SoilMeters;
                if (cover <= Meter.Zero)
                {
                    ++exposed;
                    maxLocalPitDepth = Math.Max(maxLocalPitDepth, pit);
                }
                else maxBuriedPit = Math.Max(maxBuriedPit,pit);
                maxDeviation = Math.Max(maxDeviation, column.RockMeters.Abs().Meters().ToDisplayDouble());
                if (i % patch.Side > 0)
                    maxGradient = Math.Max(maxGradient, (column.SurfaceMeters - patch[i-1].SurfaceMeters).Abs().Meters().ToDisplayDouble() * patch.Side / 2);
                if (i >= patch.Side)
                    maxGradient = Math.Max(maxGradient, (column.SurfaceMeters - patch[i-patch.Side].SurfaceMeters).Abs().Meters().ToDisplayDouble() * patch.Side / 2);
                checkedColumns++;
            }
        }
        output.WriteLine($"Examined {checkedColumns} columns, maximum local pit {maxLocalPitDepth} m, departure {maxDeviation} m, gradient {maxGradient}.");
        output.WriteLine($"Exposed {exposed}, maximum buried rock depression {maxBuriedPit:R} m, parent-mean deficit {diagnostics.MaxParentMeanDeficitMeters}, " +
            $"fluvial undershoot at commit {maxFluvialCutBelowReceiver} m.");
        Assert.True(exposed > 0);
        // Weathering produces soil and can lower buried bedrock independently
        // of flow. Check the hydraulic limit during the cut, including covered
        // columns, and the final exposed surface against all possible receivers.
        Assert.True(maxFluvialCutBelowReceiver <= Meter.Create(0.001));
        Assert.True(diagnostics.MaxPitBeforeWeatheringMeters <= Meter.Create(0.001));
        Assert.InRange(maxLocalPitDepth, 0, 0.001 + diagnostics.WeatheringAtDeepestExposedPitMeters.Meters().ToDisplayDouble());
    }

    [Fact]
    [Trait("Category", "LongRunning")]
    public void ChannelColumns_RestrictToParentBudgets_AndSurvivePaging()
    {
        using var gpu = new MikeSurvival.GpuCompute.GpuStageBCompute();
        using var terrain = new TerrainField(20260412);
        terrain.AttachStageBCompute(gpu);
        var pages = terrain.LocalFluvialErosion.StageBCoverage;
        var solved = pages.GetOrSolveBasinAt(Meter.Create(388), Meter.Create(256));
        var bank = gpu.LastBankExchange;
        output.WriteLine($"Resolved bank fluxes {bank}");
        Assert.True(bank.CoarseInterfaceTransfers > 0);
        Assert.True(bank.EqualResolutionTransfers > 0);
        Assert.True(bank.MixedResolutionTransfers > 0);
        Assert.InRange(bank.MaxVolumeErrorM3, 0f, 1e-5f);
        Assert.InRange(bank.MaxParentErrorMeters, 0f, 1e-5f);
        int medium = 0, fine = 0, checks = 0;
        double maxRockError = 0, maxSoilError = 0, relief = 0, pointError = 0, rockRelief = 0, soilRelief = 0;
        double[] volumes = new double[4];
        foreach (var (index, patch) in solved.Columns.Patches)
        {
            if (patch.Side == 4) medium++; else fine++;
            double rock = 0, soil = 0;
            int count = patch.Side * patch.Side;
            for (int i = 0; i < count; i++)
            {
                var column = patch[i];
                rock += column.RockMeters.Meters().ToDisplayDouble();
                soil += column.SoilMeters.Meters().ToDisplayDouble();
                Assert.True(solved.RegolithDepthMeters[index] + column.SoilMeters >= Meter.Zero);
                relief = Math.Max(relief, column.SurfaceMeters.Abs().Meters().ToDisplayDouble());
                rockRelief = Math.Max(rockRelief,column.RockMeters.Abs().Meters().ToDisplayDouble());
                soilRelief = Math.Max(soilRelief,column.SoilMeters.Abs().Meters().ToDisplayDouble());
            }
            if (patch.Side == 8)
            {
                const double head = 0.0; // Experimental waterline at mean parent bed.
                for (int level = 0; level < 4; level++)
                {
                    double depth = ReintegrateStorage(patch, head, 8 >> level);
                    volumes[level] += 4 * depth;
                    if (level == 3)
                        Assert.InRange(Math.Abs(depth - patch.StorageDepthMeters(Meter.Zero, Meter.Zero).Meters().ToDisplayDouble()), 0, 1e-6);
                }
            }
            maxRockError = Math.Max(maxRockError, Math.Abs(rock) / count);
            maxSoilError = Math.Max(maxSoilError, Math.Abs(soil) / count);
            int ix = index % solved.GridWidth, iz = index / solved.GridWidth;
            if (ix <= 0 || iz <= 0 || ix >= solved.GridWidth - 1 || iz >= solved.GridHeight - 1
                || !solved.InBasinMask[index + 1] || !solved.InBasinMask[index + solved.GridWidth]
                || !solved.InBasinMask[index + solved.GridWidth + 1]) continue;
            Meter x = solved.Basin.CellCenterWorldXMeters(ix) + Meter.Create(0.375);
            Meter z = solved.Basin.CellCenterWorldZMeters(iz) + Meter.Create(0.625);
            Meter direct = solved.SampleElevationLocalMeters(x, z);
            Meter paged = pages.SampleElevationLocalMeters(x, z);
            pages.SampleGeologyState(x, z, out var regolith, out var bedrock, out _, out _, out _);
            pointError = Math.Max(pointError, (direct - paged).Abs().Meters().ToDisplayDouble());
            Assert.Equal(direct, regolith + bedrock);
            checks++;
        }
        output.WriteLine($"Refined patches at 0.5m={medium}, at 0.25m={fine}, max departure={relief:F4}m, " +
            $"rock error={maxRockError:E3}m, soil error={maxSoilError:E3}m, {checks} page checks max error={pointError:E3}m.");
        output.WriteLine($"Peak rock deviation {rockRelief:F4}m, soil deviation {soilRelief:F4}m.");
        output.WriteLine($"Wet volumes on fine patches (2, 1, 0.5, 0.25 m) in m³: {string.Join(", ", volumes)}");
        Assert.True(volumes[0] < volumes[3]);
        for (int level = 1; level < volumes.Length; level++)
            Assert.True(volumes[level - 1] <= volumes[level] + 1e-8);
        Assert.True(fine > 0 && medium > 0 && checks > 0);
        Assert.True(relief > 0.001, "Resolved erosion should vary across the channel by more than a millimetre.");
        Assert.InRange(maxRockError, 0, 1e-5);
        Assert.InRange(maxSoilError, 0, 1e-5);
        Assert.InRange(pointError, 0, 1e-6);
    }
}
