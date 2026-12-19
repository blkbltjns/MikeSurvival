namespace MikeSurvival.Model;

/// <summary>
/// Two-node Gagge-style core and skin thermoregulation model: metabolic heat,
/// respiratory sensible + latent loss, vasoconstriction/vasodilation skin blood
/// flow, clothing dry + evaporative resistance, sweating capped by ambient
/// maximum evaporative cooling (E_max), shivering thermogenesis (failing in
/// severe hypothermia), and clothing wetting. Sub-stepped at &lt;= 30 s internally
/// for numerical stability and step-size invariance.
/// </summary>
internal sealed class ThermalState
{
    // --- physiological and physical constants
    /// <summary>[V] Reference body surface area (BSA) for 80 kg, 1.78 m adult (m²; DuBois 1916).</summary>
    public static readonly AreaM2 BodySurfaceAreaM2 = AreaM2.SquareMeters(1.98);
    /// <summary>[V] Mean specific heat capacity of human tissue (J/(kg·K); Gagge 1971).</summary>
    public static readonly Fraction TissueSpecificHeatJPerKgK = Fraction.Of(3470.0);

    /// <summary>[V] Neutral core temperature setpoint (°C): 37.0.</summary>
    public static readonly TempC NeutralCoreTempC = TempC.C(37.0);
    /// <summary>[V] Neutral skin temperature setpoint (°C): 33.5.</summary>
    public static readonly TempC NeutralSkinTempC = TempC.C(33.5);
    /// <summary>[V] 1 clo = 0.155 m²·K/W (Gagge 1941).</summary>
    public static readonly Fraction CloToM2KPerW = Fraction.Of(0.155);
    /// <summary>[V] Curled/sheltered sleeping posture with light bedding adds still-air
    /// boundary insulation (+1.15 clo -&gt; ~2.10 clo total; thermoneutral at 20 °C per Lin &amp; Deng 2008).</summary>
    public static readonly ThermalInsulationClo SleepBeddingBonusClo = ThermalInsulationClo.Clo(1.15);
    /// <summary>[D] Dry clothing threshold below which the body is treated as unclothed (clo): 0.01.</summary>
    public static readonly ThermalInsulationClo MinClothedInsulationClo = ThermalInsulationClo.Clo(0.01);
    /// <summary>[V] Latent heat of vaporization of sweat at skin temperature (J/kg; 1 L ≈ 1 kg water): 2,426,000.</summary>
    public static readonly Fraction VaporizationHeatJPerKg = Fraction.Of(2426000.0);
    /// <summary>[V] Latent heat of sublimation of ice at 0 °C (J/kg): 2,834,000.</summary>
    public static readonly Fraction SublimationHeatJPerKg = Fraction.Of(2834000.0);
    /// <summary>[V] Water-holding capacity of a saturated multi-layer outdoor clothing
    /// ensemble (L): 1.8 (~1.5-2.0 kg absorbed moisture; Havenith et al. 1999 / ISO 9920).</summary>
    public static readonly VolumeL GarmentWaterCapacityL = VolumeL.L(1.8);
    /// <summary>[V] Lewis relation constant for air (°C/kPa): 16.5 (ISO 7933 / ASHRAE).</summary>
    public static readonly Fraction LewisKPerKpa = Fraction.Of(16.5);
    /// <summary>[V] Sustained maximum whole-body sweat rate (L/h): 1.5 (typical range
    /// 0.5-2.0 L/h; Baker 2017, Sawka et al. 2007).</summary>
    public static readonly VolumeRateLPerHour MaxSweatRateLPerHour = VolumeRateLPerHour.LPerHour(1.5);
    /// <summary>[V] Peak shivering heat production (W): 430 (~4.9 x 88 W RMR;
    /// Eyolfson et al. 2001, Eur J Appl Physiol).</summary>
    public static readonly PowerW MaxShiveringWatts = PowerW.W(Fraction.Of(430.0));
    /// <summary>[V] Gagge/ASHRAE vasodilation coefficient CDIL (L/(m²·h·K)): 120
    /// (published 75-200 range across Gagge 1971 &amp; ASHRAE Standard 55).</summary>
    public static readonly Fraction VasodilationCoeffLPerM2HK = Fraction.Of(120.0);
    /// <summary>[V] Gagge/ASHRAE vasoconstriction coefficient CSTR (1/K): 0.5.</summary>
    public static readonly Fraction VasoconstrictionCoeffPerK = Fraction.Of(0.5);
    /// <summary>[V] Gagge/ASHRAE maximum skin blood flow max SKBF (L/(m²·h)): 90.0.</summary>
    public static readonly Fraction MaxSkinBloodFlowLPerM2H = Fraction.Of(90.0);
    /// <summary>[V] Exercise regulatory sweating coefficient CSW (g/(m²·h·K)): 380
    /// (Nadel et al. 1971 / Gagge 1986 exercise band ~350-600 so hikers reach
    /// 0.9-1.2 L/h around 38.0-38.5 °C core rather than 39.4 °C).</summary>
    public static readonly Fraction SweatDriveCoeffGPerM2HK = Fraction.Of(380.0);
    /// <summary>[V] Gagge 1971 / ASHRAE Standard 55 shivering coefficient C_shiv (W/(m²·K²)): 19.4.</summary>
    public static readonly Fraction ShiveringDriveCoeffWPerM2K2 = Fraction.Of(19.4);
    /// <summary>[V] Gagge (1971) dynamic vasoconstricted shell mass fraction bounds
    /// (alpha = clamp(0.0418 + 0.745 / (SKBF + 0.585), 0.10, 0.35); neutral SKBF = 6.3 -&gt; 0.15).</summary>
    public static readonly Fraction MinShellAlphaFrac = Fraction.Of(0.10);
    public static readonly Fraction MaxShellAlphaFrac = Fraction.Of(0.35);
    /// <summary>[V] Peripheral cold-receptor shivering asymptote (W; smooth exponential
    /// saturation with 11 K scale below 28.8 °C skin awake / 27.8 °C asleep so shivering
    /// ramps continuously without flat plateaus; Tikuisis &amp; Giesbrecht 1999).</summary>
    public static readonly PowerW PeripheralShiverMaxWatts = PowerW.W(Fraction.Of(220.0));
    /// <summary>[V] Working-muscle to central-core venous heat transport time constant (s):
    /// 180 s (~3.0 min; Kenny et al. 2003, Saltin &amp; Hermansen 1966), conserving 100% of
    /// exercise heat energy while reproducing realistic core onset lag and post-exercise thermal inertia.</summary>
    public static readonly WorldSeconds MuscleHeatTransportTauSec = WorldSeconds.Seconds(180.0);

    /// <summary>[V] Unified clinical thermal thresholds (°C and shivering interrupt power).</summary>
    public static readonly TempC MildHypothermiaC = TempC.C(35.0);
    public static readonly TempC ModerateHypothermiaC = TempC.C(33.5);
    public static readonly TempC SevereHypothermiaC = TempC.C(32.0);
    public static readonly TempC WakeColdInterruptC = TempC.C(35.5);
    public static readonly PowerW WakeShiveringInterruptWatts = PowerW.W(Fraction.Of(80.0));
    public static readonly TempC HeatStrainStartC = TempC.C(38.2);
    public static readonly TempC StrainedHeatC = TempC.C(38.5);
    public static readonly TempC WakeHeatInterruptC = TempC.C(39.0);
    public static readonly TempC CriticalHeatC = TempC.C(39.4);
    public static readonly TempC HeatStrokeC = TempC.C(40.2);

    private static readonly WorldSeconds MaxSubstepSec = WorldSeconds.Seconds(30.0);
    private const int MaxSubstepsPerCall = 1440;

    // --- persisted state
    public TempC CoreTempC { get; internal set; } = NeutralCoreTempC;
    public TempC SkinTempC { get; internal set; } = NeutralSkinTempC;
    /// <summary>Excess exercise heat transiently stored in active skeletal muscle (J)
    /// awaiting venous return to the central core (conserves first-law body enthalpy).</summary>
    public EnergyJ MuscleHeatBufferJ { get; internal set; } = EnergyJ.Zero;

    // --- last-step telemetry (derived each tick)
    public PowerW LastShiveringWatts { get; private set; } = PowerW.Zero;
    public VolumeRateLPerHour LastSweatRateLPerHour { get; private set; } = VolumeRateLPerHour.Zero;
    public PowerW LastMetabolicHeatWatts { get; private set; } = PowerW.Zero;
    public PowerW LastDryHeatLossWatts { get; private set; } = PowerW.Zero;
    public PowerW LastEvapHeatLossWatts { get; private set; } = PowerW.Zero;
    public PowerW LastRespHeatLossWatts { get; private set; } = PowerW.Zero;

    /// <summary>Relative air speed over the body combining ambient wind and 0.75x walking bellows speed.</summary>
    internal static SpeedMps RelativeAirSpeedMps(SpeedMps windSpeedMps, SpeedMps walkingSpeedMps)
    {
        SpeedMps windMps = SpeedMps.Max(SpeedMps.Zero, windSpeedMps);
        SpeedMps walkMps = SpeedMps.Max(SpeedMps.Zero, walkingSpeedMps);
        return SpeedMps.Mps(windMps.Mps() + Fraction.Of(0.75) * walkMps.Mps());
    }

    /// <summary>Effective clothing insulation (clo) including walking bellows wind penetration,
    /// wetness reduction, and curled sleeping bedding bonus — single source of truth shared by
    /// <see cref="Step"/> and shell readouts.</summary>
    internal static ThermalInsulationClo EffectiveInsulationNow(
        ClothingState clothing,
        EnvironmentState environment,
        SpeedMps walkingSpeedMps,
        bool isSleeping)
    {
        SpeedMps relAirMps = RelativeAirSpeedMps(environment.WindSpeedMps, walkingSpeedMps);
        ThermalInsulationClo totalDryClo = clothing.DryInsulationClo
            + (isSleeping ? SleepBeddingBonusClo : ThermalInsulationClo.Zero);
        return ClothingState.ApplyInsulationLosses(
            totalDryClo, clothing.WindCutFor(relAirMps), clothing.WetnessFrac);
    }

    /// <summary>Core temperature setpoint with modest circadian rhythm (±0.3 °C;
    /// nadir ~04:00, peak ~17:00; Kräuchi &amp; Wirz-Justice).</summary>
    public static TempC CoreSetpointAt(HourOfDay? phase)
        => phase is null
            ? NeutralCoreTempC
            : TempC.C(NeutralCoreTempC.Celsius() + Fraction.Of(0.30) * BodyRhythm.CosineAt(phase.Value));

    /// <summary>Dynamic DuBois body surface area (m²): 1.98 * (max(bodyMassKg, 20 kg) / 80 kg)^0.425.</summary>
    internal static AreaM2 SurfaceAreaM2For(MassKg? bodyMassKg)
    {
        MassKg mass = MassKg.Max(bodyMassKg ?? Energy.ReferenceBodyMassKg, MassKg.Kg(20.0));
        Fraction factor = (mass / Energy.ReferenceBodyMassKg).Pow(Fraction.Of(0.425));
        return BodySurfaceAreaM2 * factor;
    }

    /// <summary>Computes shivering power using the Gagge (1971) / ASHRAE Standard 55
    /// multiplicative core-skin cold signal, capping the drive to MaxShiveringWatts
    /// BEFORE applying CNS cold failure (32.5 -&gt; 30.5 °C), out-of-fuel attenuation,
    /// and dynamic exercise inhibition (Hong &amp; Nadel 1979).</summary>
    public PowerW ShiveringWattsNow(bool outOfFuel, HourOfDay? phase = null,
        PowerW exerciseWatts = default, bool sleeping = false, MassKg? bodyMassKg = null)
        => ComputeShiveringWatts(CoreTempC, SkinTempC, CoreSetpointAt(phase),
            outOfFuel, exerciseWatts, sleeping, SurfaceAreaM2For(bodyMassKg));

    /// <summary>Restores instantaneous shivering and regulatory sweating telemetry
    /// from restored core/skin temperatures so thermal readouts are immediately
    /// consistent after loading a save.</summary>
    internal void RestoreThermalTelemetry(
        bool outOfFuel,
        HourOfDay? phase,
        Fraction sweatHydrationScale,
        MassKg? bodyMassKg = null)
    {
        AreaM2 bodyAreaM2 = SurfaceAreaM2For(bodyMassKg);
        TempC setCore = CoreSetpointAt(phase);
        LastShiveringWatts = ComputeShiveringWatts(
            CoreTempC, SkinTempC, setCore, outOfFuel, PowerW.Zero, false, bodyAreaM2);
        LastSweatRateLPerHour = ComputeRegulatorySweatRate(
            CoreTempC, SkinTempC, setCore, sweatHydrationScale, bodyAreaM2);
    }

    private static PowerW ComputeShiveringWatts(TempC core, TempC skin,
        TempC setCore, bool outOfFuel, PowerW exerciseWatts, bool sleeping,
        AreaM2 bodyAreaM2)
    {
        // Peripheral cold thermoreceptors initiate shivering once skin falls below 28.8 °C
        // awake (27.8 °C asleep; Parmeggiani 2003, Tikuisis & Giesbrecht 1999), strictly
        // inhibited whenever core temperature is at or above setCore (Benzinger 1969), while
        // core cooling below setCore - 0.55 °C drives the full Gagge core-skin response.
        TempC periphThresholdC = sleeping ? TempC.C(27.8) : TempC.C(28.8);
        Fraction periphCold = (periphThresholdC - skin).Max(Fraction.Zero);
        Fraction coreWarmInhib = ((setCore.Celsius() - core.Celsius()) / Fraction.Of(0.30))
            .Limit01();
        PowerW periphDriveW = PeripheralShiverMaxWatts
            * ((Fraction.One - (-periphCold / Fraction.Of(11.0)).Exp()) * coreWarmInhib);

        TempC shiverThresholdC = setCore - Fraction.Of(0.55);
        Fraction coreCold = (shiverThresholdC - core).Max(Fraction.Zero);
        Fraction skinCold = (TempC.C(34.1) - skin).Max(Fraction.Zero);
        PowerW coreSkinDriveW = coreCold > Fraction.Zero && skinCold > Fraction.Zero
            ? PowerW.W(bodyAreaM2.SquareMeters() * ShiveringDriveCoeffWPerM2K2 * coreCold * skinCold)
            : PowerW.Zero;

        PowerW driveW = periphDriveW + coreSkinDriveW;
        if (driveW <= PowerW.Zero) return PowerW.Zero;

        // Cap physiological drive FIRST, then apply CNS hypothermia failure, out-of-fuel cut,
        // and dynamic exercise shivering inhibition so none of them can be defeated by clamping.
        PowerW cappedDriveW = PowerW.Min(driveW, MaxShiveringWatts);

        Fraction coldFailureScale = core < TempC.C(32.5)
            ? ((core - TempC.C(30.5)) / Fraction.Of(2.0)).Limit01()
            : Fraction.One;
        Fraction fuelScale = outOfFuel ? Fraction.Of(0.55) : Fraction.One;
        // Vigorous dynamic exercise progressively suppresses shivering (Hong & Nadel 1979).
        PowerW exerciseThresholdW = PowerW.W(Fraction.Of(220.0));
        Fraction exerciseInhib = exerciseWatts > exerciseThresholdW
            ? (Fraction.One - (exerciseWatts - exerciseThresholdW).W() / Fraction.Of(480.0)).Limit01()
            : Fraction.One;

        return cappedDriveW * (coldFailureScale * fuelScale * exerciseInhib);
    }

    private static VolumeRateLPerHour ComputeRegulatorySweatRate(
        TempC core, TempC skin, TempC setCore, Fraction sweatHydrationScale, AreaM2 bodyAreaM2)
    {
        Fraction warmSignal = (core - setCore).Max(Fraction.Zero);
        Fraction skinWarm = (skin - NeutralSkinTempC).Max(Fraction.Zero);
        Fraction bodyWarm = (Fraction.Of(0.90) * warmSignal + Fraction.Of(0.10) * skinWarm).Max(Fraction.Zero);
        if (bodyWarm <= Fraction.Zero)
            return VolumeRateLPerHour.Zero;

        Fraction skinExp = (((skin - NeutralSkinTempC) / Fraction.Of(10.7))
            .LimitTo(Fraction.Of(-2.0), Fraction.Of(1.5))).Exp();
        Fraction rawSweatLPerH = (SweatDriveCoeffGPerM2HK * bodyWarm * skinExp
            * sweatHydrationScale * bodyAreaM2.SquareMeters() / Fraction.Of(1000.0))
            .LimitTo(Fraction.Zero, MaxSweatRateLPerHour.LitersPerHour());
        return VolumeRateLPerHour.LPerHour(rawSweatLPerH);
    }

    /// <summary>Thermal multiplier on aerobic ceiling / sustainable pace:
    /// drops in hyperthermia (&gt; 38.2 °C; Nybo et al. 2014) and hypothermia (&lt; 35.5 °C).</summary>
    public Fraction ThermalPerformanceMultiplier()
    {
        if (CoreTempC > HeatStrainStartC)
            return (Fraction.One - Fraction.Of(0.22) * (CoreTempC - HeatStrainStartC))
                .LimitTo(Fraction.Of(0.30), Fraction.One);
        TempC hypoStartC = TempC.C(35.5);
        if (CoreTempC < hypoStartC)
            return (Fraction.One - Fraction.Of(0.20) * (hypoStartC - CoreTempC))
                .LimitTo(Fraction.Of(0.25), Fraction.One);
        return Fraction.One;
    }

    /// <summary>Cold hands/skin dexterity penalty on strength/carry when skin or core is cold.</summary>
    public Fraction ColdGripMultiplier()
    {
        if (SkinTempC >= TempC.C(24.0) && CoreTempC >= MildHypothermiaC)
            return Fraction.One;
        Fraction skinDrop = (Fraction.Of(24.0) - SkinTempC.Celsius()).Max(Fraction.Zero)
            * Fraction.Of(0.03);
        Fraction coreDrop = (MildHypothermiaC.Celsius() - CoreTempC.Celsius()).Max(Fraction.Zero)
            * Fraction.Of(0.12);
        return (Fraction.One - skinDrop - coreDrop).LimitTo(Fraction.Of(0.40), Fraction.One);
    }

    /// <summary>Plain-English felt description of thermal state, or null when comfortable.</summary>
    public string? ThermalFeltWord()
    {
        TempC core = CoreTempC;
        TempC skin = SkinTempC;
        PowerW shiverW = LastShiveringWatts;
        VolumeRateLPerHour sweatRate = LastSweatRateLPerHour;

        if (core >= HeatStrokeC)
            return "heatstroke — dangerously overheated";
        if (core >= TempC.C(39.2))
            return "severely overheated — drenched in sweat";
        if (core >= TempC.C(38.3))
            return "overheated — sweating heavily";
        if (core <= TempC.C(30.55))
            return "severe hypothermia — shivering stopped, foggy";
        if (core <= SevereHypothermiaC)
            return shiverW >= PowerW.W(Fraction.Of(20.0))
                ? "severe hypothermia — shivering failing, foggy"
                : "severe hypothermia — deeply chilled, foggy";
        if (core <= TempC.C(34.0))
            return shiverW >= PowerW.W(Fraction.Of(60.0))
                ? "hypothermic — shivering violently, clumsy"
                : "hypothermic — deeply chilled, clumsy";
        if (core <= TempC.C(35.4) || shiverW >= PowerW.W(Fraction.Of(180.0)))
        {
            if (shiverW < PowerW.W(Fraction.Of(35.0)))
                return skin <= TempC.C(24.5) ? "bitterly cold — hands numb" : "cold";
            return skin <= TempC.C(24.5)
                ? "bitterly cold, hands numb — shivering hard"
                : "cold — shivering hard";
        }
        if (core <= TempC.C(36.2) || shiverW >= PowerW.W(Fraction.Of(50.0)))
        {
            if (shiverW < PowerW.W(Fraction.Of(25.0)))
                return skin <= TempC.C(24.5) ? "bitterly cold — hands numb" : "chilled";
            return skin <= TempC.C(24.5)
                ? "bitterly cold, hands numb — shivering"
                : "chilled — shivering";
        }
        if (skin <= TempC.C(24.5))
            return shiverW >= PowerW.W(Fraction.Of(25.0))
                ? "bitterly cold, hands numb — shivering"
                : "bitterly cold — hands numb";
        // Active elevated-core sweating takes priority over mild cool-skin bands (e.g., hard climb in crisp air).
        if (core >= TempC.C(37.9) && sweatRate > VolumeRateLPerHour.LPerHour(0.45))
            return "hot and sweating heavily";
        if (core >= TempC.C(37.6) && sweatRate > VolumeRateLPerHour.LPerHour(0.25))
            return "warm and sweating";
        if (skin <= TempC.C(28.5))
            return shiverW >= PowerW.W(Fraction.Of(20.0))
                ? "cold — light shivering"
                : "cold";
        if (skin <= TempC.C(31.0))
            return shiverW >= PowerW.W(Fraction.Of(15.0))
                ? "chilly — light shivering"
                : "chilly";
        return null;
    }

    /// <summary>
    /// Integrates core temperature, skin temperature, clothing wetness, sweat output,
    /// and respiratory/insensible water losses over one tick.
    /// <paramref name="nonShiveringMetabolicWatts"/> includes basal, locomotion/carry, and
    /// digestion heat excluding shivering (live shivering is computed inside each substep).
    /// <paramref name="signedExternalWorkWatts"/> is positive uphill (leaving the body)
    /// and negative downhill (eccentric braking work dissipated as muscle heat).
    /// </summary>
    public ThermalStepResult Step(
        PowerW nonShiveringMetabolicWatts,
        PowerW signedExternalWorkWatts,
        PowerW exerciseWatts,
        bool outOfFuel,
        MassKg bodyMassKg,
        SpeedMps walkingSpeedMps,
        bool sleeping,
        EnvironmentState env,
        ClothingState clothing,
        Fraction sweatHydrationScale,
        HourOfDay? phase,
        WorldHours elapsedWorldHours,
        PowerW? basalCoreWatts = null)
    {
        WorldSeconds totalSec = elapsedWorldHours.ToWorldSeconds();
        if (totalSec <= WorldSeconds.Zero)
            return new ThermalStepResult(VolumeL.Zero, VolumeL.Zero, VolumeL.Zero, PowerW.Zero);

        int substeps = totalSec > MaxSubstepSec
            ? ModelMath.CeilingSubsteps(totalSec / MaxSubstepSec, MaxSubstepsPerCall)
            : 1;

        WorldSeconds dtSec = WorldSeconds.Seconds(totalSec.Seconds() / Fraction.Of(substeps));
        WorldHours dtHours = dtSec.ToHours();

        AreaM2 bodyAreaM2 = SurfaceAreaM2For(bodyMassKg);
        AmbientExchange ambient = ComputeAmbientExchange(env, clothing, walkingSpeedMps, sleeping, bodyAreaM2);
        TempC setCore = CoreSetpointAt(phase);

        TempC core = CoreTempC;
        TempC skin = SkinTempC;
        Fraction wetness = ambient.HasClothing ? clothing.WetnessFrac.Limit01() : Fraction.Zero;
        EnergyJ muscleHeatJ = MuscleHeatBufferJ;

        VolumeL accumSweatL = VolumeL.Zero;
        VolumeL accumRespWaterL = VolumeL.Zero;
        VolumeL accumInsensibleL = VolumeL.Zero;
        PowerW accumShiverW = PowerW.Zero;
        Fraction lastDryW = Fraction.Zero;
        Fraction lastEvapW = Fraction.Zero;
        Fraction lastRespW = Fraction.Zero;
        VolumeRateLPerHour lastSweat = VolumeRateLPerHour.Zero;
        PowerW lastSubShiverW = PowerW.Zero;

        Fraction totalBodyHeatCapJPerK = bodyMassKg.Kg() * TissueSpecificHeatJPerKgK;
        Fraction muscleDecayFactor = (-(dtSec / MuscleHeatTransportTauSec)).Exp();
        PowerW basalCoreW = basalCoreWatts
            ?? (sleeping ? NutritionStore.BasalSleepWatts : NutritionStore.BasalAwakeWatts);
        Fraction garmentCapL = GarmentWaterCapacityL.Liters();

        for (int stepIndex = 0; stepIndex < substeps; stepIndex++)
        {
            ThermalInsulationClo effClo = ClothingState.ApplyInsulationLosses(
                ambient.DryInsulationClo + ambient.SleepBonusClo, ambient.WindCutFrac, wetness);
            Fraction effCloVal = effClo.InsulationClo();
            // Gagge/ISO 7933 clothing dry resistance I_cl (m²·K/W) and area factor f_cl.
            Fraction clothingResistanceM2KPerW = effCloVal * CloToM2KPerW;
            Fraction clothingAreaFactor = Fraction.One + Fraction.Of(0.31) * effCloVal;
            Fraction dryConductanceWPerK = ambient.EffectiveAreaM2.SquareMeters()
                / (clothingResistanceM2KPerW + ambient.AirLayerResistanceM2KPerW / clothingAreaFactor);

            // Live shivering inside each substep with identical cold failure, fuel scale, and exercise inhibition.
            PowerW subShiverW = ComputeShiveringWatts(
                core, skin, setCore, outOfFuel, exerciseWatts, sleeping, bodyAreaM2);
            accumShiverW += subShiverW;

            // Gross metabolic power drives respiratory heat/water (scaled by air density P / P_0);
            // thermal heat subtracts signed external work (positive uphill leaves body; negative downhill adds eccentric heat).
            PowerW subGrossMetW = PowerW.Max(PowerW.Zero, nonShiveringMetabolicWatts + subShiverW);
            Fraction subThermalMetW = (subGrossMetW - signedExternalWorkWatts).W().Max(Fraction.Zero);
            Fraction subRespSensibleW = Fraction.Of(0.0014) * subGrossMetW.W()
                * (Fraction.Of(34.0) - ambient.AmbientC) * ambient.PressureRatio;
            Fraction subRespLatentW = (Fraction.Of(0.0173) * subGrossMetW.W()
                * (Fraction.Of(5.87) - ambient.AmbientVaporKpa.Kpa()) * ambient.PressureRatio)
                .Max(Fraction.Zero);
            Fraction subRespW = subRespSensibleW + subRespLatentW;
            accumRespWaterL += VolumeL.L(subRespLatentW * dtSec.Seconds() / VaporizationHeatJPerKg);

            // Shivering heat splits 65% central core / 35% peripheral muscle shell.
            Fraction shellShiverW = (Fraction.Of(0.35) * subShiverW.W()).Min(subThermalMetW);
            Fraction coreMetW = subThermalMetW - shellShiverW;

            // Buffer supra-basal exercise muscle heat through the working-muscle thermal
            // reservoir (tau = 180 s; Kenny et al. 2003), strictly conserving total body enthalpy.
            Fraction supraBasalExerciseW = (coreMetW - basalCoreW.W())
                .Min((exerciseWatts.W() - basalCoreW.W()).Max(Fraction.Zero))
                .Max(Fraction.Zero);
            EnergyJ nextMuscleHeatJ = EnergyJ.J(
                muscleHeatJ.J() * muscleDecayFactor
                + supraBasalExerciseW * MuscleHeatTransportTauSec.Seconds() * (Fraction.One - muscleDecayFactor));
            Fraction deliveredExerciseW = (muscleHeatJ.J() + supraBasalExerciseW * dtSec.Seconds() - nextMuscleHeatJ.J())
                / dtSec.Seconds();
            muscleHeatJ = EnergyJ.J(nextMuscleHeatJ.J().Max(Fraction.Zero));
            Fraction deliveredCoreMetW = (coreMetW - supraBasalExerciseW) + deliveredExerciseW;

            // Ambient maximum evaporative cooling E_max (W) and regulatory sweat output.
            PressureKpa skinSatVaporKpa = RockiesWeatherModel.ComputeSaturationVaporPressureWaterKpa(
                TempC.Max(skin, TempC.C(-80.0)));
            Fraction vaporGradKpa = (skinSatVaporKpa.Kpa() - ambient.AmbientVaporKpa.Kpa()).Max(Fraction.Zero);
            Fraction totalEvapResistanceM2KpaPerW =
                (clothingResistanceM2KPerW / (ambient.LewisEffKPerKpa * ambient.VaporPermeationIdx))
                + (Fraction.One / (ambient.LewisEffKPerKpa * ambient.ConvectiveCoeffWPerM2K * clothingAreaFactor));
            Fraction maxEvapCoolingW = ambient.EffectiveAreaM2.SquareMeters() * vaporGradKpa / totalEvapResistanceM2KpaPerW;

            VolumeRateLPerHour sweatRate = ComputeRegulatorySweatRate(
                core, skin, setCore, sweatHydrationScale, bodyAreaM2);
            Fraction sweatPotentialW = sweatRate.LitersPerHour() * VaporizationHeatJPerKg / Fraction.Of(3600.0);

            // Exact Gagge partition: regulatory sweat evaporates first, insensible diffusion
            // acts only on the dry skin fraction (0 W when E_max == 0 at 100% RH).
            Fraction evapSweatW = sweatPotentialW.Min(maxEvapCoolingW);
            Fraction insensibleW = (Fraction.Of(0.06) * (maxEvapCoolingW - evapSweatW).Max(Fraction.Zero))
                .Min(Fraction.Of(18.0));
            Fraction totalSkinEvapW = insensibleW + evapSweatW;

            accumSweatL += sweatRate * dtHours;
            accumInsensibleL += VolumeL.L(insensibleW * dtSec.Seconds() / VaporizationHeatJPerKg);

            // Outer-garment psychrometric evaporation runs only when wearing clothing (> 0.01 clo).
            var (garmentEvapCoolW, dryRatePerH) = ambient.HasClothing
                ? ComputeGarmentDrying(
                    ambient, skin, wetness, clothingResistanceM2KPerW, clothingAreaFactor, totalSkinEvapW)
                : (Fraction.Zero, Fraction.Zero);

            (core, skin, lastDryW) = SolveTwoNodeStep(
                core, skin, setCore,
                totalBodyHeatCapJPerK, dtSec, bodyAreaM2,
                subShiverW, sweatHydrationScale, dryConductanceWPerK,
                ambient.OperativeTempC, deliveredCoreMetW, subRespW,
                shellShiverW, totalSkinEvapW, garmentEvapCoolW);

            if (ambient.HasClothing)
            {
                Fraction excessSweatW = (sweatPotentialW - evapSweatW).Max(Fraction.Zero);
                Fraction sweatWetPerH = (excessSweatW * Fraction.Of(3600.0) / VaporizationHeatJPerKg) / garmentCapL;
                wetness = (wetness + (ambient.RainWettingPerHour + sweatWetPerH - dryRatePerH) * dtHours.Hours())
                    .Limit01();
            }

            lastEvapW = totalSkinEvapW + garmentEvapCoolW;
            lastRespW = subRespW;
            lastSweat = sweatRate;
            lastSubShiverW = subShiverW;
        }

        PowerW meanShiverW = accumShiverW / Fraction.Of(substeps);
        CoreTempC = core;
        SkinTempC = skin;
        MuscleHeatBufferJ = muscleHeatJ;
        clothing.WetnessFrac = wetness;

        LastShiveringWatts = lastSubShiverW;
        LastMetabolicHeatWatts = PowerW.Max(
            PowerW.Zero, nonShiveringMetabolicWatts + lastSubShiverW - signedExternalWorkWatts);
        LastDryHeatLossWatts = PowerW.W(lastDryW);
        LastEvapHeatLossWatts = PowerW.W(lastEvapW);
        LastRespHeatLossWatts = PowerW.W(lastRespW);
        LastSweatRateLPerHour = lastSweat;

        return new ThermalStepResult(
            accumSweatL,
            accumRespWaterL,
            accumInsensibleL,
            meanShiverW);
    }

    private readonly record struct AmbientExchange(
        AreaM2 BodyAreaM2,
        AreaM2 EffectiveAreaM2,
        Fraction AmbientC,
        Fraction RelativeHumidityFrac,
        Fraction PrecipitationFrac,
        PressureKpa AmbientVaporKpa,
        Fraction PressureRatio,
        Fraction ConvectiveCoeffWPerM2K,
        Fraction LewisEffKPerKpa,
        Fraction TotalDryCoeffWPerM2K,
        Fraction AirLayerResistanceM2KPerW,
        Fraction OperativeTempC,
        ThermalInsulationClo DryInsulationClo,
        ThermalInsulationClo SleepBonusClo,
        Fraction WindCutFrac,
        Fraction VaporPermeationIdx,
        bool HasClothing,
        Fraction RainWettingPerHour);

    private static AmbientExchange ComputeAmbientExchange(
        EnvironmentState env,
        ClothingState clothing,
        SpeedMps walkingSpeedMps,
        bool sleeping,
        AreaM2 bodyAreaM2)
    {
        AreaM2 effectiveAreaM2 = sleeping ? bodyAreaM2 * Fraction.Of(0.85) : bodyAreaM2;
        Fraction ambientC = env.AmbientTempC.Celsius();
        Fraction rh = env.RelativeHumidityFrac.Limit01();
        Fraction solar = sleeping ? Fraction.Zero : env.SolarRadiationWPerM2.WPerM2().Max(Fraction.Zero);
        Fraction precip = env.PrecipitationFrac.Limit01();

        PressureKpa ambientSatVaporKpa = RockiesWeatherModel.ComputeSaturationVaporPressureWaterKpa(
            TempC.Max(env.AmbientTempC, TempC.C(-80.0)));
        PressureKpa ambientVaporKpa = ambientSatVaporKpa * rh;

        SpeedMps relAirMps = RelativeAirSpeedMps(env.WindSpeedMps, walkingSpeedMps);
        // Sea-level convective transfer coefficient h_{c,0} (W/(m²·K)), scaled by air pressure:
        // h_c(P) = h_{c,0} * (P / P_0)^0.55, L_R(P) = 16.5 * (P_0 / P) K/kPa.
        Fraction seaLevelConvCoeff = (Fraction.Of(8.3) * relAirMps.Mps().Pow(Fraction.Of(0.60)))
            .Max(Fraction.Of(3.1));
        Fraction pressureRatio = (env.StationPressureKpa / EnvironmentState.StandardSeaLevelPressureKpa)
            .LimitTo(Fraction.Of(0.25), Fraction.Of(1.15));
        Fraction convectiveCoeffWPerM2K = seaLevelConvCoeff * pressureRatio.Pow(Fraction.Of(0.55));
        Fraction lewisEffKPerKpa = LewisKPerKpa / pressureRatio;
        Fraction totalDryCoeffWPerM2K = convectiveCoeffWPerM2K + Fraction.Of(4.7);
        Fraction airLayerResistanceM2KPerW = Fraction.One / totalDryCoeffWPerM2K;
        // ISO 7933 upright human solar load: absorptance (~0.68) * projected area (~0.32) ≈ 0.22.
        Fraction operativeTempC = ambientC + solar * Fraction.Of(0.22) / totalDryCoeffWPerM2K;

        ThermalInsulationClo dryClo = clothing.DryInsulationClo;
        ThermalInsulationClo sleepBonusClo = sleeping ? SleepBeddingBonusClo : ThermalInsulationClo.Zero;
        Fraction waterproof = clothing.WaterproofFrac.Limit01();
        Fraction windCutFrac = clothing.WindCutFor(relAirMps);
        Fraction vaporPermeationIdx = (Fraction.Of(0.52) - Fraction.Of(0.30) * waterproof)
            .LimitTo(Fraction.Of(0.20), Fraction.Of(0.55));
        bool hasClothing = dryClo > MinClothedInsulationClo;
        Fraction rainWettingPerHour = hasClothing
            ? precip * (Fraction.One - waterproof) * Fraction.Of(0.55)
            : Fraction.Zero;

        return new AmbientExchange(
            bodyAreaM2,
            effectiveAreaM2,
            ambientC,
            rh,
            precip,
            ambientVaporKpa,
            pressureRatio,
            convectiveCoeffWPerM2K,
            lewisEffKPerKpa,
            totalDryCoeffWPerM2K,
            airLayerResistanceM2KPerW,
            operativeTempC,
            dryClo,
            sleepBonusClo,
            windCutFrac,
            vaporPermeationIdx,
            hasClothing,
            rainWettingPerHour);
    }

    /// <summary>Outer-garment psychrometric evaporation (Lewis relation across outer garment
    /// + air-layer resistance divided by 1.8 L garment water capacity; ISO 7933 / Havenith et al. 1999),
    /// with smooth [-2, 0] °C freezing transition toward ice sublimation.</summary>
    private static (Fraction GarmentEvapCoolW, Fraction DryRatePerH) ComputeGarmentDrying(
        in AmbientExchange ambient,
        TempC skinTempC,
        Fraction wetnessFrac,
        Fraction clothingResistanceM2KPerW,
        Fraction clothingAreaFactor,
        Fraction totalSkinEvapW)
    {
        Fraction outerGarmentC = ambient.OperativeTempC
            + Fraction.Of(0.25) * (skinTempC.Celsius() - ambient.OperativeTempC)
            * (Fraction.One - ambient.RelativeHumidityFrac);
        Fraction clampedMidC = outerGarmentC.Max(Fraction.Of(-80.0));
        PressureKpa midSatVaporKpa = RockiesWeatherModel.ComputeSaturationVaporPressureWaterKpa(
            TempC.C(clampedMidC));
        Fraction midVpdKpa = (midSatVaporKpa.Kpa() - ambient.AmbientVaporKpa.Kpa()).Max(Fraction.Zero);
        Fraction frozenFrac = ((-outerGarmentC) / Fraction.Of(2.0)).Limit01();
        Fraction dryLatentJPerKg = VaporizationHeatJPerKg
            + frozenFrac * (SublimationHeatJPerKg - VaporizationHeatJPerKg);
        Fraction frozenDiffScale = Fraction.One - Fraction.Of(0.75) * frozenFrac;
        Fraction garmentEvapResistanceM2KpaPerW =
            (Fraction.Of(0.5) * clothingResistanceM2KPerW / (ambient.LewisEffKPerKpa * ambient.VaporPermeationIdx))
            + (Fraction.One / (ambient.LewisEffKPerKpa * ambient.ConvectiveCoeffWPerM2K * clothingAreaFactor));
        Fraction innerDryResistanceM2KPerW = Fraction.Of(0.5) * clothingResistanceM2KPerW;
        Fraction outerDryResistanceM2KPerW = Fraction.Of(0.5) * clothingResistanceM2KPerW
            + (Fraction.One / (ambient.TotalDryCoeffWPerM2K * clothingAreaFactor));
        Fraction denom = clampedMidC + Fraction.Of(237.3);
        VaporPressureSlopeKpaPerC satSlopeKpaPerC = VaporPressureSlopeKpaPerC.KpaPerC(
            midSatVaporKpa.Kpa() * Fraction.Of(4098.17) / (denom * denom));
        Fraction psychroScale = Fraction.One
            / (Fraction.One + satSlopeKpaPerC.KpaPerC() * outerDryResistanceM2KPerW / garmentEvapResistanceM2KpaPerW);
        Fraction netDryVpdKpa = (midVpdKpa
            - (totalSkinEvapW / ambient.EffectiveAreaM2.SquareMeters()) * garmentEvapResistanceM2KpaPerW)
            .Max(Fraction.Zero);
        Fraction wetTaper = wetnessFrac > Fraction.Zero
            ? (wetnessFrac * Fraction.Of(1.5)).Min(Fraction.One)
            : Fraction.Zero;
        Fraction dryFluxW = wetTaper * (Fraction.One - ambient.PrecipitationFrac) * frozenDiffScale * psychroScale
            * ambient.EffectiveAreaM2.SquareMeters() * netDryVpdKpa / garmentEvapResistanceM2KpaPerW;
        Fraction skinEvapShare = outerDryResistanceM2KPerW / (innerDryResistanceM2KPerW + outerDryResistanceM2KPerW);
        Fraction garmentEvapCoolW = dryFluxW * skinEvapShare;
        Fraction dryRatePerH = (dryFluxW * Fraction.Of(3600.0) / dryLatentJPerKg)
            / GarmentWaterCapacityL.Liters();
        return (garmentEvapCoolW, dryRatePerH);
    }

    /// <summary>Implicit 2x2 Gagge (1971) core/skin thermal balance step. Dynamic vasoconstricted
    /// shell mass fraction alpha applies strictly to thermal capacitances; core-to-skin heat
    /// transfer occurs exclusively through passive tissue + skin blood flow + shivering perfusion.</summary>
    private static (TempC NextCore, TempC NextSkin, Fraction DryLossW) SolveTwoNodeStep(
        TempC core,
        TempC skin,
        TempC setCore,
        Fraction totalBodyHeatCapJPerK,
        WorldSeconds dtSec,
        AreaM2 bodyAreaM2,
        PowerW subShiverW,
        Fraction sweatHydrationScale,
        Fraction dryConductanceWPerK,
        Fraction operativeTempC,
        Fraction deliveredCoreMetW,
        Fraction subRespW,
        Fraction shellShiverW,
        Fraction totalSkinEvapW,
        Fraction garmentEvapCoolW)
    {
        Fraction warmSignal = (core - setCore).Max(Fraction.Zero);
        Fraction coldSignal = (NeutralSkinTempC - skin).Max(Fraction.Zero);
        // Gagge (1971) skin blood flow SKBF (L/(m²·h)).
        Fraction skinBloodFlowLPerM2H = (Fraction.Of(6.3) + VasodilationCoeffLPerM2HK * warmSignal)
            / (Fraction.One + VasoconstrictionCoeffPerK * coldSignal);
        skinBloodFlowLPerM2H = (skinBloodFlowLPerM2H * (Fraction.Of(0.50) + Fraction.Of(0.50) * sweatHydrationScale))
            .LimitTo(Fraction.Of(0.5), MaxSkinBloodFlowLPerM2H);

        Fraction shellMassFrac = (Fraction.Of(0.0418) + Fraction.Of(0.745) / (skinBloodFlowLPerM2H + Fraction.Of(0.585)))
            .LimitTo(MinShellAlphaFrac, MaxShellAlphaFrac);
        Fraction coreCapPerSec = totalBodyHeatCapJPerK * (Fraction.One - shellMassFrac) / dtSec.Seconds();
        Fraction shellCapPerSec = totalBodyHeatCapJPerK * shellMassFrac / dtSec.Seconds();

        // Passive tissue conductance + active skin blood flow + shivering muscle perfusion (0.032 W/K per W shivering).
        Fraction coreToSkinWPerK = bodyAreaM2.SquareMeters()
            * (Fraction.Of(5.28) + Fraction.Of(1.163) * skinBloodFlowLPerM2H)
            + Fraction.Of(0.032) * subShiverW.W();

        Fraction a11 = coreCapPerSec + coreToSkinWPerK;
        Fraction a22 = shellCapPerSec + coreToSkinWPerK + dryConductanceWPerK;
        Fraction b1 = coreCapPerSec * core.Celsius() + deliveredCoreMetW - subRespW;
        Fraction b2 = shellCapPerSec * skin.Celsius() + shellShiverW
            + dryConductanceWPerK * operativeTempC - totalSkinEvapW - garmentEvapCoolW;
        Fraction det = a11 * a22 - coreToSkinWPerK * coreToSkinWPerK;

        TempC nextCore = TempC.C(((b1 * a22 + coreToSkinWPerK * b2) / det)
            .LimitTo(Fraction.Of(24.0), Fraction.Of(44.0)));
        TempC nextSkin = TempC.C(((a11 * b2 + b1 * coreToSkinWPerK) / det)
            .LimitTo(Fraction.Of(-2.0), Fraction.Of(45.0)));
        Fraction dryLossW = dryConductanceWPerK * (nextSkin.Celsius() - operativeTempC);
        return (nextCore, nextSkin, dryLossW);
    }

    public void CopyFrom(ThermalState other)
    {
        CoreTempC = other.CoreTempC;
        SkinTempC = other.SkinTempC;
        MuscleHeatBufferJ = other.MuscleHeatBufferJ;
        LastShiveringWatts = other.LastShiveringWatts;
        LastSweatRateLPerHour = other.LastSweatRateLPerHour;
        LastMetabolicHeatWatts = other.LastMetabolicHeatWatts;
        LastDryHeatLossWatts = other.LastDryHeatLossWatts;
        LastEvapHeatLossWatts = other.LastEvapHeatLossWatts;
        LastRespHeatLossWatts = other.LastRespHeatLossWatts;
    }
}

internal readonly record struct ThermalStepResult(
    VolumeL SweatLossL,
    VolumeL RespiratoryWaterLossL,
    VolumeL InsensibleWaterLossL,
    PowerW ShiveringWatts);
