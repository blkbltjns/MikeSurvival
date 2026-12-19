namespace MikeSurvival.Model;

public sealed partial class TerrainField
{
    private static readonly Fraction ManningDepthExponent = Fraction.Of(2.0 / 3.0);

    public WaterSample SampleWatershedWater(Meter xMeters, Meter zMeters)
    {
        SampleWatershedCell(xMeters, zMeters, out _, out WaterSample hydroSample);
        return hydroSample;
    }

    /// <summary>
    /// Single-pass effective bed elevation (carved Stage B + live GPU bedload + <see cref="DynamicWater"/> bed edits)
    /// and authoritative watershed hydrology readout without 2D dynamic water-surface overrides.
    /// </summary>
    /// <returns>Whether the live 2 m watershed covered this column and supplied routed hydraulics.</returns>
    internal bool SampleWatershedCell(
        Meter xMeters,
        Meter zMeters,
        out Meter bedElevationMeters,
        out WaterSample hydroSample,
        bool measureSection = true,
        ILiveWaterView? view = null)
    {
        LocalFluvialSample solved = StageBCoverage.SampleAt(xMeters, zMeters, includeGeology: false);
        return SampleWatershedCellCore(xMeters, zMeters, in solved, out bedElevationMeters, out hydroSample, measureSection, view);
    }

    private Meter NaturalBedChange(Meter xMeters, Meter zMeters)
    {
        IUnified2mHydrologySource? unified = Unified2mHydrology;
        return unified != null && unified.TrySampleBedDeltaMeters(xMeters, zMeters, out Meter delta)
            ? delta
            : Meter.Zero;
    }

    private bool SampleWatershedCellCore(
        Meter xMeters,
        Meter zMeters,
        in LocalFluvialSample fluvial,
        out Meter bedElevationMeters,
        out WaterSample hydroSample,
        bool measureSection = true,
        ILiveWaterView? view = null)
    {
        ILiveWaterView? live = view ?? Unified2mHydrology;
        Meter? stage = null;
        Fraction sat2m = Fraction.Zero;
        Fraction dirX2m = Fraction.Zero;
        Fraction dirZ2m = Fraction.Zero;
        SpeedMps speed2m = SpeedMps.Zero;
        Meter parentBedDeltaMeters = Meter.Zero;

        bool covered = live != null && live.TrySampleColumn(
            xMeters, zMeters, out parentBedDeltaMeters, out stage,
            out sat2m, out speed2m, out dirX2m, out dirZ2m);
        if (!covered)
            parentBedDeltaMeters = Meter.Zero;

        Meter dynamicBedDeltaMeters = DynamicWater.HasBedEdits
            ? DynamicWater.SampleBedDeltaMeters(xMeters, zMeters)
            : Meter.Zero;
        bedElevationMeters = fluvial.SurfaceElevMeters + parentBedDeltaMeters + dynamicBedDeltaMeters;
        Meter bedCarve = Meter.Max(Meter.Zero, fluvial.BedCarveMeters + (fluvial.SurfaceElevMeters - bedElevationMeters));

        if (covered)
        {
            // Compare the unrounded head in BuildUnified2mWaterSample. Meter.Max
            // rounds to micrometres and would erase a shallower physical film.
            Meter depth2m = stage is Meter stageAsl
                ? (stageAsl - ValleyDatumAslMeters) - bedElevationMeters
                : Meter.Zero;
            hydroSample = BuildUnified2mWaterSample(
                live, xMeters, zMeters, bedElevationMeters, bedCarve,
                sat2m, depth2m, speed2m, dirX2m, dirZ2m, measureSection);
            return true;
        }

        hydroSample = WaterSample.Dry(bedElevationMeters, bedCarve);
        return false;
    }

    private static WaterSample BuildUnified2mWaterSample(
        ILiveWaterView? sections,
        Meter xMeters,
        Meter zMeters,
        Meter bedElevationMeters,
        Meter bedCarveMeters,
        Fraction sat2m,
        Meter depth2m,
        SpeedMps speed2m,
        Fraction dirX2m,
        Fraction dirZ2m,
        bool measureSection)
    {
        if (depth2m.Meters() <= Fraction.Zero)
        {
            return new WaterSample(
                bedElevationMeters, Meter.Zero, Meter.Zero,
                bedCarveMeters, SpeedMps.Zero, DischargeM3PerSec.Zero, Fraction.Zero, Fraction.Zero,
                sat2m.Limit01(), ChannelSlope.Zero, FroudeNumber.Zero);
        }

        Fraction dirLen = (dirX2m * dirX2m + dirZ2m * dirZ2m).Sqrt();
        Fraction flowDirX = dirLen > TinyVectorLength ? dirX2m / dirLen : Fraction.Zero;
        Fraction flowDirZ = dirLen > TinyVectorLength ? dirZ2m / dirLen : Fraction.Zero;

        // Integrate the signed flux on the local normal, at the resolution of the
        // routed water. Opposing currents subtract. No preferred section at rest.
        Meter widthMeters = Meter.Zero;
        DischargeM3PerSec dischargeM3PerSec = DischargeM3PerSec.Zero;
        ChannelSlope slope = ChannelSlope.Zero;
        if (speed2m > SpeedMps.Zero && dirLen > TinyVectorLength)
        {
            if (measureSection && sections != null)
                sections.MeasureSection(xMeters, zMeters, flowDirX, flowDirZ, out widthMeters, out dischargeM3PerSec);
            Fraction ratio = UnifiedWatershedConstants.ManningN.N() * speed2m.Mps()
                / depth2m.Meters().Pow(ManningDepthExponent);
            slope = ChannelSlope.Ratio(ratio * ratio);
        }

        FroudeNumber froude = FroudeNumber.From(speed2m, depth2m);
        return new WaterSample(
            bedElevationMeters + depth2m,
            depth2m,
            widthMeters,
            bedCarveMeters,
            speed2m,
            dischargeM3PerSec,
            flowDirX,
            flowDirZ,
            Fraction.One,
            slope,
            froude);
    }

    /// <summary>Tests current inundation over the circular footprint.</summary>
    public bool IsClearOfFluvialChannel(Meter xMeters, Meter zMeters, Meter footprintRadiusMeters)
        => IsRootFootprintDry(xMeters, zMeters, Meter.Max(Meter.Zero, footprintRadiusMeters), allowWetBank: true);

    /// <summary>
    /// Returns true when a riparian-adapted plant (willow/alder shrub, sedge, rush) clears active
    /// submerged channel water by <paramref name="clearanceRadiusMeters"/> while permitting moist,
    /// carved creek banks right up to the wetted channel margin.
    /// </summary>
    public bool IsClearForRiparianPlant(Meter xMeters, Meter zMeters, Meter clearanceRadiusMeters)
        => IsRootFootprintDry(xMeters, zMeters, clearanceRadiusMeters, allowWetBank: true);

    /// <summary>Herbaceous upland plants need an exposed, unsaturated footprint. Past incision alone does not exclude them.</summary>
    public bool IsClearForUplandGroundCover(Meter xMeters, Meter zMeters, Meter footprintRadiusMeters)
        => IsRootFootprintDry(xMeters, zMeters, footprintRadiusMeters, allowWetBank: false);

    private bool IsRootFootprintDry(Meter xMeters, Meter zMeters, Meter radiusMeters, bool allowWetBank)
    {
        bool IsProbeClear(Meter px, Meter pz)
        {
            WaterSample live = WaterAt(px, pz);
            return !live.IsSubmerged
                && live.WaterDepthMeters <= RootWaterThresholdMeters
                && (allowWetBank || live.WetnessFrac <= FluvialClearanceMaxWetnessFrac);
        }

        if (!IsProbeClear(xMeters, zMeters))
            return false;
        if (radiusMeters <= Meter.Zero)
            return true;

        Meter diagOffset = radiusMeters * DiagonalRootOffset;
        return IsProbeClear(xMeters + radiusMeters, zMeters)
            && IsProbeClear(xMeters - radiusMeters, zMeters)
            && IsProbeClear(xMeters, zMeters + radiusMeters)
            && IsProbeClear(xMeters, zMeters - radiusMeters)
            && IsProbeClear(xMeters + diagOffset, zMeters + diagOffset)
            && IsProbeClear(xMeters - diagOffset, zMeters + diagOffset)
            && IsProbeClear(xMeters + diagOffset, zMeters - diagOffset)
            && IsProbeClear(xMeters - diagOffset, zMeters - diagOffset);
    }

    /// <summary>
    /// 2D proximity-weighted acoustic kinetic-power index (<c>0.5 * rho * h * dx * v^3 * w(r)</c>)
    /// summed over live 2 m surface-water cells within <paramref name="radiusMeters"/> of
    /// (<paramref name="centerXMeters"/>, <paramref name="centerZMeters"/>) for stream-audio gain.
    /// </summary>
    public PowerW SampleNearbyStreamKineticPowerW(Meter centerXMeters, Meter centerZMeters, Meter radiusMeters)
    {
        if (radiusMeters <= Meter.Zero)
            return PowerW.Zero;

        Meter stepMeters = UnifiedWatershedConstants.CellSizeMeters;
        AreaM2 radiusSq = radiusMeters * radiusMeters;
        AreaM2 stepSq = stepMeters * stepMeters;
        Fraction halfRho = HalfFrac * UnifiedWatershedConstants.WaterDensityKgPerM3.KgPerM3();
        int maxSteps = (radiusMeters / stepMeters).FloorToInt();
        Fraction powerSumW = Fraction.Zero;

        for (int iz = -maxSteps; iz <= maxSteps; iz++)
        {
            Meter dz = stepMeters * Fraction.Of(iz);
            for (int ix = -maxSteps; ix <= maxSteps; ix++)
            {
                Meter dx = stepMeters * Fraction.Of(ix);
                AreaM2 distanceSq = dx * dx + dz * dz;
                if (distanceSq >= radiusSq)
                    continue;
                if (!TrySampleUnified2mSurfaceWater(
                        centerXMeters + dx,
                        centerZMeters + dz,
                        out Meter depth, out SpeedMps speed, out _, out _))
                    continue;
                Fraction depthM = depth.Meters();
                Fraction speedMps = speed.Mps();
                if (depthM <= Fraction.Zero || speedMps <= Fraction.Zero)
                    continue;
                // [D] Smooth 2D radial acoustic attenuation kernel over the search radius.
                Fraction attenuation = (Fraction.One - distanceSq / radiusSq) / (Fraction.One + distanceSq / stepSq);
                powerSumW += halfRho * depthM * stepMeters.Meters() * speedMps * speedMps * speedMps * attenuation;
            }
        }
        return PowerW.W(powerSumW);
    }

    /// <summary>
    /// Samples snow water equivalent (m) at (<paramref name="xMeters"/>, <paramref name="zMeters"/>)
    /// from 2 m <see cref="Unified2mHydrology"/> when attached and covered.
    /// </summary>
    public bool TrySampleWatershedSnowSweMeters(Meter xMeters, Meter zMeters, out Meter snowSweMeters)
    {
        IUnified2mHydrologySource? unified = Unified2mHydrology;
        if (unified is not null
            && unified.TrySampleAt(xMeters, zMeters, out Meter swe2m, out _, out _, out _, out _, out _))
        {
            snowSweMeters = swe2m;
            return true;
        }

        snowSweMeters = Meter.Zero;
        return false;
    }

    /// <summary>
    /// Samples authoritative 2 m surface water depth, flow speed, and flow direction directly from
    /// <see cref="Unified2mHydrology"/> when attached and covering (<paramref name="xMeters"/>, <paramref name="zMeters"/>).
    /// </summary>
    public bool TrySampleUnified2mSurfaceWater(
        Meter xMeters,
        Meter zMeters,
        out Meter surfaceDepthMeters,
        out SpeedMps flowSpeedMps,
        out Fraction flowDirXFrac,
        out Fraction flowDirZFrac)
    {
        IUnified2mHydrologySource? unified = Unified2mHydrology;
        if (unified is not null
            && unified.TrySampleAt(
                xMeters, zMeters,
                out _, out _,
                out surfaceDepthMeters, out flowSpeedMps, out flowDirXFrac, out flowDirZFrac))
        {
            return true;
        }

        surfaceDepthMeters = Meter.Zero;
        flowSpeedMps = SpeedMps.Zero;
        flowDirXFrac = Fraction.Zero;
        flowDirZFrac = Fraction.Zero;
        return false;
    }

    /// <summary>
    /// Samples the pre-Day-1 2 m climate-year moisture/snow/standing-water summary from
    /// <see cref="Unified2mHydrology"/> when attached and covering (<paramref name="xMeters"/>, <paramref name="zMeters"/>).
    /// </summary>
    public bool TrySampleUnified2mClimateSummary(
        Meter xMeters,
        Meter zMeters,
        out UnifiedCell2mClimateSummary summary)
    {
        IUnified2mHydrologySource? unified = Unified2mHydrology;
        if (unified is not null && unified.TrySampleClimateSummary(xMeters, zMeters, out summary))
            return true;

        summary = default;
        return false;
    }

    public Meter SampleSurfaceIceMeters(Meter xMeters, Meter zMeters)
        => Unified2mHydrology?.SampleSurfaceIceMeters(xMeters, zMeters) ?? Meter.Zero;

    internal void ApplyWaterInputs(WaterColumnInput[] inputs)
    {
        if (inputs.Length == 0)
            return;

        IUnified2mHydrologySource? source = Unified2mHydrology;
        if (source is null)
        {
            for (int i = 0; i < inputs.Length; i++)
            {
                if (inputs[i].Kind is not (WaterInputKind.Earth or WaterInputKind.Obstacle))
                    throw new WaterInputUnavailableException();
            }
            return; // Terrain-only worlds have no hydraulic state for earth/obstacle updates.
        }

        if (!source.TryApplyInputs(inputs))
            throw new WaterInputUnavailableException();

        BumpUnified2mHydrologyRevision();
    }
}
