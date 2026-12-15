using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

[Collection("VulkanGpu")]
public sealed class WatershedResistanceTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, -1)]
    public void ObliqueSheet_AcceleratesAlongTheFallLineAndConservesWater(int east, int south)
    {
        // A steady depth on an impermeable plane gives the vector Manning
        // transient U(t) = U_terminal tanh(g S t / U_terminal). Binary grades
        // keep the plane exact even after the GPU receives float elevations.
        const int side = 96, count = side * side;
        const double depth = 1.0 / 16;
        double sx = east / 128.0, sz = south / 128.0;
        double slope = Math.Sqrt(sx * sx + sz * sz);
        double terminal = Math.Pow(depth, 2.0 / 3) * Math.Sqrt(slope)
            / UnifiedWatershedConstants.ManningN.N().ToDisplayDouble();
        double expected = terminal * Math.Tanh(
            UnifiedWatershedConstants.GravityMps2.ToDisplayDouble() * slope * 60 / terminal);
        var cells = Enumerable.Range(0, count).Select(i =>
            WatershedExperiment.Bed(2600 - 2 * (sx * (i % side) + sz * (i / side)))).ToArray();
        int outlet = south > 0 ? count - 1 : side - 1;
        var area = AreaM2.SquareMeters(4 * count);
        var descriptor = new UnifiedSubBasinDescriptor(UnifiedSubBasinId.FromPourPoint(1, 1),
            Meter.Zero, Meter.Zero, side, side, WorldGrid.L0Meters, area, area, count,
            outlet % side, outlet / side, Meter.Create(2594), Meter.Create(2606),
            cells[outlet].ElevAslMeters, outletStepX: 1);
        var grid = new UnifiedBasinStaticGrid(descriptor, cells);
        var initial = Enumerable.Repeat(WatershedExperiment.Store(depth), count).ToArray();
        using var gpu = new GpuWatershedCompute();
        foreach (int steps in new[] { 960, 1920 })
        {
            gpu.LoadSubBasin(grid, initial);
            gpu.AdvanceCanonicalMinutes(1, WatershedExperiment.SummerNoon(), WorldTimeSeconds.Zero, steps);
            var end = gpu.ReadBackFullDynamicState();
            double volume = WatershedExperiment.AccountedWaterM3(end);
            Assert.InRange(Math.Abs(volume / (4 * count * depth) - 1), 0, 1e-5);
            // The central gauge is over 90 m from the walls. A gravity wave
            // in this sheet travels less than 48 m in one minute.
            var gauge = end[(side / 2) * side + side / 2];
            double h = gauge.SurfaceDepthMeters.Meters().ToDisplayDouble();
            double u = gauge.QxM2PerSec.ToDisplayDouble() / h;
            double v = gauge.QzM2PerSec.ToDisplayDouble() / h;
            double along = (u * sx + v * sz) / slope;
            double across = (v * sx - u * sz) / slope;
            Assert.InRange(Math.Abs(across), 0, expected * 0.01);
            Assert.InRange(Math.Abs(along - expected), 0, expected * 0.01);
        }
    }
}
