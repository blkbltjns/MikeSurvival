using MikeSurvival.GpuCompute;

namespace MikeSurvival.Model.Tests;

/// <summary>32 x 32 real watershed cells, crossing a tile boundary in each direction.</summary>
internal sealed class WatershedExperiment
{
    public const int Side = 32;

    /// <summary>Solid grain fraction of alluvial bed material (1 - 0.35 porosity).</summary>
    public const double BedSolidFraction = 0.65;

    /// <summary>Solid volume per meter of bed change for one 0.5 m subcell (0.5 * 0.5 * 0.65 m^2).</summary>
    public const double SubcellSolidAreaM2 = 0.5 * 0.5 * BedSolidFraction;

    /// <summary>Solid volume per meter of mean bed change for one 2 m parent cell (2 * 2 * 0.65 m^2).</summary>
    public const double ParentCellSolidAreaM2 = 4.0 * BedSolidFraction;

    private static readonly double ParentCellAreaM2 = WorldGrid.L0AreaM2.SquareMeters().ToDisplayDouble();

    public readonly UnifiedBasinStaticGrid Grid;
    public readonly UnifiedCell2mDynamic[] Initial = new UnifiedCell2mDynamic[Side * Side];

    public static int CellIndex(int x, int z, int width = Side) => z * width + x;

    public static Meter CellCenterMeters(int cellIndex)
        => WorldGrid.L0Meters * Fraction.Of(cellIndex) + Meter.Create(1.0);

    public static UnifiedCell2mStatic Bed(
        double elevAslMeters,
        double regolithDepthMeters = 0,
        double normalZFrac = 0,
        double d50Meters = 0.025)
        => new(
            elevAslMeters: Meter.Create(elevAslMeters),
            regolithDepthMeters: Meter.Create(regolithDepthMeters),
            normalXFrac: Fraction.Zero,
            normalYFrac: Fraction.Of(Math.Sqrt(1.0 - normalZFrac * normalZFrac)),
            normalZFrac: Fraction.Of(normalZFrac),
            canopyShadeFrac: Fraction.Zero,
            canopySnowPassFrac: Fraction.One,
            treeLai: LeafAreaIndex.Zero,
            rootDepthMeters: Meter.Zero,
            inBasin: true,
            d50Meters: Meter.Create(d50Meters));

    public static UnifiedCell2mStatic Rock(double elevAslMeters, double d50Meters = 0.0021)
        => Bed(elevAslMeters, regolithDepthMeters: 0, normalZFrac: 0, d50Meters: d50Meters);

    public static UnifiedCell2mDynamic Store(
        double surfaceDepthMeters = 0,
        double soilWaterMeters = 0,
        double snowWaterEquivalentMeters = 0,
        double lossAccumMeters = 0,
        double iceThicknessMeters = 0)
        => new(
            snowWaterEquivalentMeters: Meter.Create(snowWaterEquivalentMeters),
            soilWaterMeters: Meter.Create(soilWaterMeters),
            surfaceDepthMeters: Meter.Create(surfaceDepthMeters),
            cumInfilMeters: Meter.Zero,
            qxM2PerSec: UnitDischargeM2PerSec.Zero,
            qzM2PerSec: UnitDischargeM2PerSec.Zero,
            canopyStoreMeters: Meter.Zero,
            lossAccumMeters: Meter.Create(lossAccumMeters),
            iceThicknessMeters: Meter.Create(iceThicknessMeters));

    public static UnifiedSubBasinDescriptor CreateBoxDescriptor(
        UnifiedSubBasinId id,
        Meter originXMeters,
        Meter originZMeters,
        int gridWidth,
        int gridHeight,
        Meter minElevAslMeters,
        Meter maxElevAslMeters,
        Meter pourPointElevAslMeters,
        int pourPointCellX = 0,
        int pourPointCellZ = 0,
        long? inBasinCellCount = null,
        IReadOnlyList<UnifiedOutletFace>? outletFaces = null,
        UnifiedSubBasinL3Extent l3Extent = default,
        (long X, long Z)? publicationSector = null)
    {
        long activeCells = inBasinCellCount ?? (long)gridWidth * gridHeight;
        AreaM2 area = AreaM2.SquareMeters(ParentCellAreaM2 * activeCells);
        IReadOnlyList<UnifiedOutletFace> faces = outletFaces
            ?? new[] { UnifiedOutletFace.FreeDrain(pourPointCellZ * gridWidth + pourPointCellX) };
        return new UnifiedSubBasinDescriptor(
            id: id,
            grid: new UnifiedSubBasinGridBounds(originXMeters, originZMeters, gridWidth, gridHeight, WorldGrid.L0Meters),
            drainageAreaM2: area,
            inBasinCellCount: activeCells,
            pourPointCellX: pourPointCellX,
            pourPointCellZ: pourPointCellZ,
            minElevAslMeters: minElevAslMeters,
            maxElevAslMeters: maxElevAslMeters,
            pourPointElevAslMeters: pourPointElevAslMeters,
            outletFaces: faces,
            l3Extent: l3Extent,
            publicationSector: publicationSector);
    }

    public WatershedExperiment(Func<int, int, UnifiedCell2mStatic> bed)
    {
        UnifiedCell2mStatic[] cells = Enumerable.Range(0, Side * Side)
            .Select(i => bed(i % Side, i / Side))
            .ToArray();
        UnifiedSubBasinDescriptor descriptor = CreateBoxDescriptor(
            id: UnifiedSubBasinId.FromPourPoint(0, 0),
            originXMeters: Meter.Zero,
            originZMeters: Meter.Zero,
            gridWidth: Side,
            gridHeight: Side,
            minElevAslMeters: cells.MinBy(c => c.ElevAslMeters.Meters().ToDisplayDouble()).ElevAslMeters,
            maxElevAslMeters: cells.MaxBy(c => c.ElevAslMeters.Meters().ToDisplayDouble()).ElevAslMeters,
            pourPointElevAslMeters: cells[0].ElevAslMeters);
        Grid = new UnifiedBasinStaticGrid(descriptor, cells);
    }

    public static RockiesWeatherModel SummerNoon(RockiesWeatherOverride weatherOverride = RockiesWeatherOverride.ClearWarm) =>
        new(20260412, startDayOfYear: Fraction.Of(170), startHourOfDay: HourOfDay.Hours(12))
        {
            Override = weatherOverride,
        };

    // LossAccum includes surface export, sublimation and evapotranspiration.
    public static double AccountedWaterM3(UnifiedCell2mDynamic[] state) =>
        state.Sum(c => (c.SnowWaterEquivalentMeters + c.SoilWaterMeters + c.SurfaceDepthMeters
            + c.IceThicknessMeters * Fraction.Of(0.917) + c.CanopyStoreMeters + c.LossAccumMeters)
            .Meters().ToDisplayDouble()) * ParentCellAreaM2;

    /// <summary>
    /// Integrates one minute of bilinearly interpolated weather-lattice rainfall over a square
    /// [0, sideCells * cellSizeMeters]^2 basin anchored at (0, 0).
    /// </summary>
    public static double ExpectedBilinearRainM3(
        RockiesWeatherModel weather,
        int sideCells,
        WorldTimeSeconds startTime,
        double cellSizeMeters = 2.0,
        double elevAslMeters = 2800.0)
    {
        Meter pitch = WorldGrid.L6Meters;
        double pitchMeters = pitch.Meters().ToDisplayDouble();
        Assert.True(sideCells * cellSizeMeters <= pitchMeters,
            $"Square basin span ({sideCells * cellSizeMeters} m) must stay within one weather-lattice pitch ({pitchMeters} m).");

        double centroidMeters = 0.5 * sideCells * cellSizeMeters;
        double f = centroidMeters / pitchMeters;
        Meter sampleElev = Meter.Create(elevAslMeters);
        double RateMmPerHour(Meter xMeters, Meter zMeters) => weather
            .SampleAt(xMeters, zMeters, sampleElev, startTime)
            .PrecipRateMmPerHour.MmPerHour().ToDisplayDouble();

        double meanMmPerHour = (1.0 - f) * (1.0 - f) * RateMmPerHour(Meter.Zero, Meter.Zero)
            + f * (1.0 - f) * (RateMmPerHour(pitch, Meter.Zero) + RateMmPerHour(Meter.Zero, pitch))
            + f * f * RateMmPerHour(pitch, pitch);
        double footprintAreaM2 = cellSizeMeters * cellSizeMeters * sideCells * sideCells;
        return meanMmPerHour * footprintAreaM2 / (1000.0 * 60.0);
    }

    /// <summary>Exact uniform-depth transient speed U(t) = U_terminal * tanh(g * S * t / U_terminal) under Manning drag.</summary>
    public static double ManningTransientSpeedMps(double depthMeters, double slope, double durationSeconds = 60.0)
    {
        double roughness = UnifiedWatershedConstants.ManningN.N().ToDisplayDouble();
        double gravity = UnifiedWatershedConstants.GravityMps2.Mps2().ToDisplayDouble();
        double terminalMps = Math.Pow(depthMeters, 2.0 / 3.0) * Math.Sqrt(slope) / roughness;
        return terminalMps * Math.Tanh(gravity * slope * durationSeconds / terminalMps);
    }

    public static Task RunCoalescedLiveTickAsync(
        GpuWatershedCompute gpu,
        GpuWatershedCompute.CoalescedLiveRequest request,
        Action<GpuWatershedCompute.CoalescedLiveRequest> execute)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        gpu.PostCoalescedLiveRequest(request, dispatched =>
        {
            try
            {
                execute(dispatched);
                done.TrySetResult();
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public void AssertWaterBalance(UnifiedCell2mDynamic[] end)
    {
        double initialM3 = AccountedWaterM3(Initial);
        double errorM3 = Math.Abs(AccountedWaterM3(end) - initialM3);
        Assert.InRange(errorM3, 0, 1e-5 * initialM3);
        Assert.All(end, c => Assert.True(
            double.IsFinite(c.QxM2PerSec.M2PerSec().ToDisplayDouble())
            && double.IsFinite(c.QzM2PerSec.M2PerSec().ToDisplayDouble())));
    }
}
