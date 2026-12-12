using System.Reflection;

namespace MikeSurvival.Model.Tests;

/// <summary>The contract gate: no public or internal member of the model
/// declares a bare System.Double, outside the type system's own raw entries
/// and the named constants-surface coefficients.</summary>
public class ContractGateTests
{
    /// <summary>The model's raw numbers: published coefficients with no
    /// quantity type, the tables they are read through, and the interpolation
    /// helper whose parameter is such a table.</summary>
    private static readonly HashSet<string> ConstantsSurfaceRaw = new()
    {
        "WorldClock.FactorSleepDilation",
        "Energy.Vo2maxMlPerKgMin",
        "Energy.ReserveRefillFastShareFrac",
        "Energy.ReserveRefillSlowShareFrac",
        "Energy.GaitCycleFrac",
        "Energy.AllocationFrac",
        "Energy.CrossoverFrac",
        "Energy.MuscleShareFrac",
        "Energy.GlycogenStoreG",
        "Energy.ChoKcalPerG",
        "Energy.AwakeGlycogenPctPerHour",
        "Energy.SleepGlycogenPctPerHour",
        "Energy.DigestionClearanceKcalPerHour",
        "Energy.EccRateFrac",
        "Energy.CpChoLossFrac",
        "Energy.CircadianAmplitudeFrac",
        "Energy.CombatIntensityFrac",
        "Energy.EimdCostFrac",
        "Energy.EimdCostMaxFrac",
        "Energy.RestIntensityFrac",
        "Energy.LadderMets",
        "Energy.CouplingAdditionalFrac",
        "Energy.CouplingMassFrac",
        "Energy.EnduranceSpan",
        "Energy.EnduranceExponent",
        "Energy.StrengthYieldAtMaxPctPerHour",
        "Energy.StrengthYieldExponent",
        "Energy.StrengthLightSlopePctPerHour",
        "Energy.StrengthYieldFloorPctPerHour",
        "Energy.DayStrengthLossPctPerHour",
        "Energy.StrengthPremiumScale",
        "Energy.StrengthDiscreteMultiplier",
        "GlycogenStore.Interpolate",
        "Fraction.ToDisplayDouble",
    };

    /// <summary>Shrink-only allowlist of bare float/double members in
    /// DynamicWaterField.cs pending full Units conversion.</summary>
    private static readonly HashSet<string> BareFloatAllowlist = new()
    {
        "DynamicWaterField.CellSizeMeters",
        "DynamicWaterField.BlockSpanMeters",
        "DynamicWaterField.LiveCarvingMorfac",
        "DynamicWaterField.SlowPhysicsIntervalSec",
        "DynamicWaterField.CollectTurbulenceEmitters",
        "DynamicWaterField.FillBlockVisualGrid65",
        "DynamicWaterField.FillBlockSurfaceStateArrays",
        "DynamicWaterField.TrySampleSurfaceState",
        "WaterBlock.OriginXMeters",
        "WaterBlock.OriginZMeters",
        "WaterBlock.MaxAbsBedDeltaMeters",
        "WaterBlock.MaxWaveSpeedMps",
        "WaterBlock.CalmDurationSeconds",
        "WaterBlock.LastMaxCarveDeltaMeters",
        "WaterBlock.UnreportedBedRevisionCarveMeters",
        "WaterBlock.UnreportedTerrainCellDeltaMeters",
        "WaterBlock.LastSurfaceChangeMeters",
        "WaterBlock.FillSurfaceStateArrays",
        "WaterBlock.AppendTurbulenceEmitters",
        "WaterBlock.FillVisualGrid65",
        "WaterBlock.SampleSurfaceState",
        "WaterBlock..ctor",
    };

    [Fact]
    public void NoModelMemberDeclaresABareDouble()
    {
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            if (type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute))
                || type.Name.StartsWith('<'))
                continue;
            bool isBaseUnit = type.IsDefined(typeof(BaseUnitAttribute));
            bool isUnit = type.IsDefined(typeof(UnitAttribute));
            foreach (MemberInfo member in ScannedMembers(type))
            {
                string key = $"{type.Name}.{member.Name}";
                if (ConstantsSurfaceRaw.Contains(key)) continue;
                if (BareFloatAllowlist.Contains(key)) continue;
                if (isBaseUnit) continue;
                if (isUnit && UnitRawEntryAllows(type, member)) continue;
                foreach (Type declared in DeclaredTypes(member))
                {
                    if (ContainsFloatOrDouble(declared))
                    {
                        failures.Add($"{type.FullName}.{member.Name} declares " +
                            $"{declared.Name} — a bare float/double outside the type " +
                            "system's own raw entries.");
                    }
                }
            }
        }
        Assert.True(failures.Count == 0,
            "Bare floats or doubles in the model's public or internal surface:\n"
            + string.Join("\n", failures));
    }

    [Fact]
    public void NoUnitTypeExposesItsRawValue()
    {
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            if (!type.IsDefined(typeof(UnitAttribute), inherit: false))
                continue;
            PropertyInfo? value = type.GetProperty("Value",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (value is not null && value.GetMethod is { IsPublic: true })
                failures.Add($"{type.FullName}.Value is public — a unit's raw " +
                    "number must stay internal, behind factories and operators.");
        }
        Assert.True(failures.Count == 0,
            "Unit types publishing their raw value:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void TheGroupsAndTheFuelStoreAreNotPublic()    {
        Assert.True(typeof(MuscleGroup).IsNotPublic);
        Assert.True(typeof(GlycogenStore).IsNotPublic);
    }

    [Fact]
    public void TheModelIsNotAFriendOfTheUnits()
    {
        var friends = typeof(Meter).Assembly
            .GetCustomAttributes<System.Runtime.CompilerServices.InternalsVisibleToAttribute>()
            .Select(friend => friend.AssemblyName.Split(',')[0])
            .ToList();
        Assert.DoesNotContain("MikeSurvival.Model", friends);
    }

    [Fact]
    public void UnitTypesCarryTheMarker()
    {
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            if (type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute))
                || type.Name.StartsWith('<'))
                continue;
            bool marked = type.IsDefined(typeof(UnitAttribute));
            if (type.IsDefined(typeof(BaseUnitAttribute)) && !marked)
                failures.Add($"{type.FullName} is a base unit without [Unit].");
            PropertyInfo? value = type.GetProperty("Value",
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            if (value is { PropertyType: not null } && value.PropertyType == typeof(double)
                && !marked)
                failures.Add($"{type.FullName} exposes a raw Value but carries no " +
                    "[Unit] marker.");
            if (marked && !type.IsValueType)
                failures.Add($"{type.FullName} is marked [Unit] but is not a value " +
                    "type; unit quantities are readonly structs.");
        }
        Assert.True(failures.Count == 0,
            "Unit-marker contract broken:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void FractionUsesExactComparisonAndMeterMatchesRoundingAcrossMagnitudes()
    {
        double[] bases = { 0.0, 1.0, 2.0, 10.0, 1e4, 1e6, 1e8, -1.0, -2.0, -1e4 };
        foreach (double b in bases)
        {
            double fa = b - 5e-10;
            double fb = b + 5e-10;
            Fraction f1 = Fraction.Of(fa);
            Fraction f2 = Fraction.Of(fb);
            Assert.Equal(fa == fb, f1 == f2);
            Assert.Equal(fa != fb, f1 != f2);
            Assert.Equal(fa < fb, f1 < f2);
            Assert.Equal(fa <= fb, f1 <= f2);
            Assert.Equal(fa > fb, f1 > f2);
            Assert.Equal(fa >= fb, f1 >= f2);
            if (f1 == f2) Assert.Equal(f1.GetHashCode(), f2.GetHashCode());

            double ma = b - 5e-7;
            double mb = b + 5e-7;
            double rMa = Math.Round(ma, 6);
            double rMb = Math.Round(mb, 6);
            Meter m1 = Meter.Create(ma);
            Meter m2 = Meter.Create(mb);
            Assert.Equal(rMa == rMb, m1 == m2);
            Assert.Equal(rMa != rMb, m1 != m2);
            Assert.Equal(rMa < rMb, m1 < m2);
            Assert.Equal(rMa <= rMb, m1 <= m2);
            Assert.Equal(rMa > rMb, m1 > m2);
            Assert.Equal(rMa >= rMb, m1 >= m2);
            if (m1 == m2) Assert.Equal(m1.GetHashCode(), m2.GetHashCode());
        }

        // Small scientific ratios must not underflow to zero in comparisons, and -0.0 == +0.0.
        Assert.True(Fraction.Of(1e-12) > Fraction.Zero);
        Assert.True(Fraction.Of(-0.0) == Fraction.Zero);
        Assert.Equal(Fraction.Zero.GetHashCode(), Fraction.Of(-0.0).GetHashCode());
    }

    [Fact]
    public void NewUnitTypesRejectNonFiniteAndNegativeValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.G(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.G(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.FromArithmetic(Fraction.Of(double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassRateGPerMin.GPerMin(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeRateLPerHour.LPerHour(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => SoluteMmol.Mmol(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => SoluteMmol.FromArithmetic(Fraction.Of(double.PositiveInfinity)));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalInsulationClo.Clo(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.Of(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PressureKpa.Kpa(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PressureKpa.Kpa(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DensityKgPerM3.KgPerM3(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DensityKgPerM3.KgPerM3(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AngleRad.Radians(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => AngleRad.Degrees(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrecipRateMmPerHour.MmPerHour(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PrecipRateMmPerHour.MmPerHour(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => IrradianceWPerM2.WPerM2(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => IrradianceWPerM2.WPerM2(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyHz.Hz(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => FrequencyHz.Hz(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => NumberDensityPerM3.PerM3(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => NumberDensityPerM3.PerM3(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExtinctionPerMeter.PerMeter(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ExtinctionPerMeter.PerMeter(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AreaM2.SquareMeters(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => AreaM2.SquareMeters(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldYears.Years(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldYears.Years(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiffusivityM2PerYear.M2PerYear(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiffusivityM2PerYear.M2PerYear(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ErodibilityPerYear.PerYear(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ErodibilityPerYear.PerYear(-0.1));

        // Watershed history & volume/sediment units
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.Seconds(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.Seconds(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.Seconds(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.FromDays(-10.0) - WorldTimeSeconds.FromDays(-5.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeM3.CubicMeters(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeM3.CubicMeters(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SedimentFluxM3PerSec.M3PerSec(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => SedimentFluxM3PerSec.M3PerSec(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SedimentFluxM3PerSec.FromVolumeRate(VolumeM3.CubicMeters(1.0), WorldSeconds.Zero));

        // Ecohydrology units
        Assert.Throws<ArgumentOutOfRangeException>(() => LeafAreaIndex.Of(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => LeafAreaIndex.Of(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LeafAreaIndex.FromCanopyArea(AreaM2.SquareMeters(10.0), AreaM2.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiomassKgPerM2.KgPerM2(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiomassKgPerM2.KgPerM2(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpecificLeafAreaM2PerKg.M2PerKg(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpecificLeafAreaM2PerKg.M2PerKg(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpecificLeafAreaM2PerKg.M2PerKg(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConductanceMps.Mps(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConductanceMps.Mps(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => VaporPressureSlopeKpaPerC.KpaPerC(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => VaporPressureSlopeKpaPerC.KpaPerC(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => VaporPressureSlopeKpaPerC.KpaPerC(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StemsPerHectare.PerHectare(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => StemsPerHectare.PerHectare(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => StemsPerHectare.FromCountInArea(-1, AreaM2.SquareMeters(2916.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DegreeDaysC.DegreeDays(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DegreeDaysC.DegreeDays(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiomassRateKgPerM2PerDay.KgPerM2PerDay(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => BiomassRateKgPerM2PerDay.KgPerM2PerDay(-0.1));
    }

    [Fact]
    public void WatershedAndEcohydrologyUnitsComposeDimensionally()
    {
        // Signed WorldTimeSeconds preserves negative pre-Day-0 epochs and exact elapsed WorldSeconds
        WorldTimeSeconds geolStart = WorldTimeSeconds.FromYears(-3000.0);
        WorldTimeSeconds oct1 = WorldTimeSeconds.FromDays(-212.0);
        WorldTimeSeconds day0 = WorldTimeSeconds.Epoch;
        Assert.True(geolStart < oct1 && oct1 < day0);
        Assert.Equal(WorldSeconds.Seconds(212.0 * 86400.0), day0 - oct1);
        Assert.Equal(day0, oct1 + WorldSeconds.Seconds(212.0 * 86400.0));
        Assert.Equal(oct1, day0 - WorldSeconds.Seconds(212.0 * 86400.0));
        Assert.Equal(-212.0, oct1.ToWorldDays().ToDisplayDouble(), 9);
        Assert.Equal(-212.0 * 86400.0, WorldTimeSeconds.SignedDelta(oct1, day0).ToDisplayDouble(), 6);

        // VolumeM3 & SedimentFluxM3PerSec conservation closure (L3 = 54 × 54 m = 2,916 m²)
        AreaM2 cellArea = AreaM2.SquareMeters(2916.0);
        Meter waterDepth = Meter.Create(0.25);
        VolumeM3 cellVol = cellArea * waterDepth;
        Assert.Equal(VolumeM3.CubicMeters(729.0), cellVol);
        Assert.Equal(cellVol, waterDepth * cellArea);
        Assert.Equal(waterDepth, cellVol / cellArea);

        WorldSeconds dtHour = WorldSeconds.Seconds(3600.0);
        DischargeM3PerSec q = cellVol / dtHour;
        Assert.Equal(cellVol, q * dtHour);

        SedimentFluxM3PerSec qs = SedimentFluxM3PerSec.FromVolumeRate(VolumeM3.CubicMeters(18.0), dtHour);
        Assert.Equal(VolumeM3.CubicMeters(18.0), qs * dtHour);

        // Ecohydrology dimensional closure (AreaM2 / AreaM2 stays Fraction)
        Fraction areaRatio = AreaM2.SquareMeters(8748.0) / cellArea;
        Assert.Equal(3.0, areaRatio.ToDisplayDouble(), 9);
        LeafAreaIndex canopyLai = LeafAreaIndex.FromCanopyArea(AreaM2.SquareMeters(8748.0), cellArea);
        Assert.Equal(LeafAreaIndex.Of(3.0), canopyLai);

        BiomassKgPerM2 grassBio = BiomassKgPerM2.KgPerM2(0.15);
        SpecificLeafAreaM2PerKg grassSla = SpecificLeafAreaM2PerKg.FromRatio(AreaM2.SquareMeters(16.0), Kilogram.Create(1.0));
        Assert.Equal(LeafAreaIndex.Of(2.4), grassBio * grassSla);
        Assert.Equal(MassKg.From(Kilogram.Create(437.4)), grassBio * cellArea);

        BiomassRateKgPerM2PerDay nppRate = BiomassRateKgPerM2PerDay.KgPerM2PerDay(0.024);
        Assert.Equal(BiomassKgPerM2.KgPerM2(0.001), nppRate * dtHour);

        // Penman-Monteith conductance & vapor-pressure slope closure
        ConductanceMps ga = ConductanceMps.FromSpeed(SpeedMps.Mps(Fraction.Of(0.05)));
        ConductanceMps gc = ConductanceMps.Mps(0.005);
        Assert.Equal(10.0, (ga / gc).ToDisplayDouble(), 9);

        VaporPressureSlopeKpaPerC delta = VaporPressureSlopeKpaPerC.KpaPerC(0.11);
        VaporPressureSlopeKpaPerC gamma = VaporPressureSlopeKpaPerC.KpaPerC(0.046);
        Fraction radWeight = delta / (delta + gamma * (Fraction.One + ga / gc));
        Assert.InRange(radWeight.ToDisplayDouble(), 0.15, 0.25);

        StemsPerHectare density = StemsPerHectare.FromCountInArea(80, cellArea);
        Assert.Equal(80.0, (density * cellArea).ToDisplayDouble(), 6);

        DegreeDaysC gdd = DegreeDaysC.FromDailyExcess(TempC.C(12.0), TempC.C(5.0), Fraction.One);
        Assert.Equal(DegreeDaysC.DegreeDays(7.0), gdd);
    }

    [Fact]
    public void SnowAndPrecipitationTypesDeclareNoBareFloatOrDouble()
    {
        Type[] snowAndPrecipTypes =
        {
            typeof(SnowpackPhysics),
            typeof(SnowSupportSample),
            typeof(SnowTrackField),
            typeof(SnowTrackStamp),
            typeof(PrecipitationPhysics),
            typeof(PrecipitationDynamicsSample),
        };

        var failures = new List<string>();
        foreach (Type type in snowAndPrecipTypes)
        {
            foreach (MemberInfo member in ScannedMembers(type))
            {
                foreach (Type declared in DeclaredTypes(member))
                {
                    if (ContainsFloatOrDouble(declared))
                    {
                        failures.Add($"{type.FullName}.{member.Name} declares " +
                            $"{declared.Name} — bare float/double is forbidden on snow/precip signatures.");
                    }
                }
            }
        }

        Assert.True(failures.Count == 0,
            "Bare floats or doubles in snowpack/precipitation public or internal surface:\n"
            + string.Join("\n", failures));
    }

    [Fact]
    public void ModelPhysicsFilesDoNotCallToDisplayDoubleExceptAllowlist()
    {
        string repoRoot = FindRepoRoot();
        string modelDir = Path.Combine(repoRoot, "src", "MikeSurvival.Model");
        Assert.True(Directory.Exists(modelDir), $"Expected model directory at {modelDir}");

        // Shrink-only allowlist of files pending pure Units arithmetic.
        // Every other model file must have ZERO .ToDisplayDouble() calls.
        var allowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DynamicWaterField.cs",
        };

        var failures = new List<string>();
        foreach (string path in Directory.EnumerateFiles(modelDir, "*.cs", SearchOption.AllDirectories))
        {
            string relPath = Path.GetRelativePath(modelDir, path);
            if (allowlist.Contains(relPath))
                continue;

            string source = File.ReadAllText(path);
            if (source.Contains("ToDisplayDouble", StringComparison.Ordinal))
            {
                failures.Add($"{relPath} calls ToDisplayDouble inside model physics code.");
            }
        }

        Assert.True(failures.Count == 0,
            "Model files must compose strictly through MikeSurvival.Units without ToDisplayDouble:\n"
            + string.Join("\n", failures));
    }

    [Fact]
    public void LocalFluvialTypesDeclareNoBareFloatOrDouble()
    {
        Type[] fluvialTypes =
        {
            typeof(LocalFluvialErosionField),
            typeof(LocalFluvialSample),
            typeof(WorldGrid),
            typeof(IStageBSubBasinCompute),
            typeof(StageBSubBasinInput),
            typeof(StageBSubBasinOutput),
            typeof(StageBL3Container),
            typeof(StageBPhysicsConstants),
            typeof(StageBCoverageStatus),
            typeof(StageBSubBasinSolver),
            typeof(StageBCoverageManager),
            typeof(VoronoiRockiesTerrain),
            typeof(VoronoiRockiesSample),
            typeof(VoronoiResamplePatchSnapshot),
            typeof(HydrologyField),
            typeof(WaterSample),
            typeof(StreamReachSegment),
            typeof(NearestStreamSample),
            typeof(UnifiedWatershedPartitionResult),
            typeof(UnifiedWatershedPartition),
            typeof(UnifiedWatershedForcing),
            typeof(UnifiedWatershedPhysicsParams),
            typeof(UnifiedUpstreamEntryInflow),
            typeof(UnifiedBasinMassAudit),
            typeof(UnifiedSubBasinId),
            typeof(UnifiedUpstreamEntryCell),
            typeof(UnifiedSubBasinDescriptor),
            typeof(SubBasinMouthHydrograph),
            typeof(UnifiedCell2mStatic),
            typeof(UnifiedCell2mDynamic),
            typeof(UnifiedCell2mClimateSummary),
            typeof(UnifiedBasinStaticGrid),
            typeof(IUnified2mHydrologySource),
            typeof(UnifiedWatershedConstants),
            typeof(TerrainField),
        };

        var failures = new List<string>();
        foreach (Type type in fluvialTypes)
        {
            foreach (MemberInfo member in ScannedMembers(type))
            {
                foreach (Type declared in DeclaredTypes(member))
                {
                    if (ContainsFloatOrDouble(declared))
                    {
                        failures.Add($"{type.FullName}.{member.Name} declares " +
                            $"{declared.Name} — bare float/double is forbidden on WorldGrid/StageB/LocalFluvial signatures.");
                    }
                }
            }
        }

        Assert.True(failures.Count == 0,
            "Bare floats or doubles in WorldGrid/StageB/LocalFluvial surface:\n"
            + string.Join("\n", failures));
    }

    /// <summary>Every type the gate governs: the model's own, and the unit
    /// types' own assembly, which the same contract covers: a quantity's raw
    /// number is sealed there, and its factories check their domain.</summary>
    private static IEnumerable<Type> GatedTypes()
    {
        foreach (Type type in typeof(Energy).Assembly.GetTypes())
            yield return type;
        foreach (Type type in typeof(Meter).Assembly.GetTypes())
            yield return type;
    }

    /// <summary>The members the gate scans: public and internal fields,
    /// properties, methods (the type's own, not property accessors), and
    /// constructors.</summary>
    private static IEnumerable<MemberInfo> ScannedMembers(Type type)
    {
        const BindingFlags Scan = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.DeclaredOnly;
        foreach (FieldInfo field in type.GetFields(Scan))
            if (!field.IsPrivate && !field.IsFamily && !field.Name.StartsWith('<'))
                yield return field;
        foreach (PropertyInfo property in type.GetProperties(Scan))
            if (property.GetMethod is { } getter && (getter.IsPublic || getter.IsAssembly)
                    && !getter.IsPrivate
                || property.SetMethod is { } setter && (setter.IsPublic || setter.IsAssembly))
                yield return property;
        foreach (MethodInfo method in type.GetMethods(Scan))
            if (!method.IsPrivate && !method.IsSpecialName && !method.IsFamily)
                yield return method;
        foreach (ConstructorInfo ctor in type.GetConstructors(Scan))
            if (ctor.IsPublic || ctor.IsAssembly)
                yield return ctor;
    }

    /// <summary>The quantity types' own raw entries: the readout (Value) and
    /// the factories that build the type itself from raw numbers: the parse
    /// factories and the internal FromRaw.</summary>
    private static bool UnitRawEntryAllows(Type type, MemberInfo member)
    {
        if (member is PropertyInfo property)
            return property.Name == "Value";
        if (member is MethodInfo method && method.IsStatic
            && method.ReturnType == type)
            return true;
        return false;
    }

    /// <summary>The types a member's signature declares: the field or
    /// property type, or a method's return type and parameter types.</summary>
    private static IEnumerable<Type> DeclaredTypes(MemberInfo member)
    {
        switch (member)
        {
            case FieldInfo field:
                yield return field.FieldType;
                break;
            case PropertyInfo property:
                yield return property.PropertyType;
                break;
            case MethodInfo method:
                yield return method.ReturnType;
                foreach (ParameterInfo parameter in method.GetParameters())
                    yield return parameter.ParameterType;
                break;
            case ConstructorInfo ctor:
                foreach (ParameterInfo parameter in ctor.GetParameters())
                    yield return parameter.ParameterType;
                break;
        }
    }

    /// <summary>Whether the type is float or double, or embeds one through
    /// by-ref, arrays, or generic arguments.</summary>
    private static bool ContainsFloatOrDouble(Type type)
    {
        if (type == typeof(double) || type == typeof(float)) return true;
        if (type.IsByRef || type.IsArray) return ContainsFloatOrDouble(type.GetElementType()!);
        if (type.IsGenericType)
            return type.GetGenericArguments().Any(ContainsFloatOrDouble);
        return false;
    }

    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "MikeSurvival.slnx")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException($"Could not locate MikeSurvival.slnx above {AppContext.BaseDirectory}");
    }
}
