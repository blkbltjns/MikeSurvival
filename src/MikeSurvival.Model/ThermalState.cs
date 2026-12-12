namespace MikeSurvival.Model;

/// <summary>
/// Two-node Gagge-style core and skin thermoregulation model: metabolic heat,
/// respiratory sensible + latent loss, vasoconstriction/vasodilation skin blood
/// flow, clothing dry + evaporative resistance, sweating capped by ambient E_max,
/// shivering thermogenesis (failing in severe hypothermia), and clothing wetting.
/// Sub-stepped at &lt;= 30 s internally for numerical stability and step-size invariance.
/// </summary>
internal sealed class ThermalState
{
    // --- physiological and physical constants
    /// <summary>[V] Body surface area for 80 kg, 1.78 m reference adult (m²; DuBois 1916).</summary>
    public static readonly Fraction BodySurfaceAreaM2 = Fraction.Of(1.98);
    /// <summary>[V] Mean specific heat capacity of human tissue (J/(kg·K); Gagge 1971).</summary>
    public static readonly Fraction TissueSpecificHeatJPerKgK = Fraction.Of(3470.0);

    /// <summary>[V] Neutral core temperature setpoint (°C): 37.0.</summary>
    public static readonly TempC NeutralCoreTempC = TempC.C(37.0);
    /// <summary>[V] Neutral skin temperature setpoint (°C): 33.5.</summary>
    public static readonly TempC NeutralSkinTempC = TempC.C(33.5);
    /// <summary>[V] 1 clo = 0.155 m²·K/W (Gagge 1941).</summary>
    public static readonly Fraction CloToM2KPerW = Fraction.Of(0.155);
    /// <summary>[V] Latent heat of vaporization of sweat at skin temperature (J/L): 2,426,000.</summary>
    public static readonly Fraction LatentHeatJPerL = Fraction.Of(2426000.0);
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
    public static readonly Fraction GaggeCdil = Fraction.Of(120.0);
    /// <summary>[V] Gagge/ASHRAE vasoconstriction coefficient CSTR (1/K): 0.5.</summary>
    public static readonly Fraction GaggeCstr = Fraction.Of(0.5);
    /// <summary>[V] Gagge/ASHRAE maximum skin blood flow (L/(m²·h)): 90.0.</summary>
    public static readonly Fraction GaggeMaxSkbf = Fraction.Of(90.0);
    /// <summary>[V] Exercise regulatory sweating coefficient CSW (g/(m²·h·K)): 380
    /// (Nadel et al. 1971 / Gagge 1986 exercise band ~350-600 so hikers reach
    /// 0.9-1.2 L/h around 38.0-38.5 °C core rather than 39.4 °C).</summary>
    public static readonly Fraction GaggeCsw = Fraction.Of(380.0);
    /// <summary>[V] Gagge (1971) dynamic vasoconstricted shell mass fraction bounds and neutral value
    /// (alpha = clamp(0.0418 + 0.745 / (SKBF + 0.585), 0.10, 0.35); neutral SKBF = 6.3 -> 0.15).</summary>
    public static readonly Fraction NeutralShellAlphaFrac = Fraction.Of(0.15);
    public static readonly Fraction MinShellAlphaFrac = Fraction.Of(0.10);
    public static readonly Fraction MaxShellAlphaFrac = Fraction.Of(0.35);
    public static readonly Fraction ShellMassFrac = NeutralShellAlphaFrac;
    /// <summary>[V] Peripheral cold-receptor shivering asymptote (W; smooth exponential
    /// saturation with 11 K scale below 28.8 °C skin awake / 27.8 °C asleep so shivering
    /// ramps continuously without flat plateaus; Tikuisis &amp; Giesbrecht 1999).</summary>
    public static readonly PowerW PeripheralShiverMaxWatts = PowerW.W(Fraction.Of(220.0));
    /// <summary>[V] Working-muscle to central-core venous heat transport time constant (s):
    /// 180 s (~3.0 min; Kenny et al. 2003, Saltin &amp; Hermansen 1966), conserving 100% of
    /// exercise heat energy while reproducing realistic core onset lag and post-exercise thermal inertia.</summary>
    public static readonly WorldSeconds MuscleHeatTransportTauSec = WorldSeconds.Seconds(180.0);

    /// <summary>[V] Clinical thermal thresholds (°C).</summary>
    public static readonly TempC MildHypothermiaC = TempC.C(35.0);
    public static readonly TempC ModerateHypothermiaC = TempC.C(33.5);
    public static readonly TempC SevereHypothermiaC = TempC.C(32.0);
    public static readonly TempC WakeColdInterruptC = TempC.C(35.5);
    public static readonly TempC HeatStrainStartC = TempC.C(38.2);
    public static readonly TempC WakeHeatInterruptC = TempC.C(39.0);
    public static readonly TempC HeatStrokeC = TempC.C(40.2);

    private static readonly WorldSeconds MaxSubstepSec = WorldSeconds.Seconds(30.0);
    private const int MaxSubstepsPerCall = 1440;

    // --- persisted state
    public TempC CoreTempC { get; internal set; } = NeutralCoreTempC;
    public TempC SkinTempC { get; internal set; } = NeutralSkinTempC;
    /// <summary>Excess exercise heat transiently stored in active skeletal muscle (J)
    /// awaiting venous return to the central core (conserves first-law body enthalpy).</summary>
    public EnergyJ MuscleHeatBufferJ { get; internal set; } = EnergyJ.J(Fraction.Zero);
    private Fraction _shellAlphaFrac = NeutralShellAlphaFrac;

    // --- cached environmental derivatives (pure optimization, never persisted)
    private TempC? _cachedAmbC;
    private Fraction _cachedAmbSatKpa;
    private SpeedMps? _cachedRelAirMps;
    private Fraction _cachedHc;

    /// <summary>[V] Gagge 1971 / ASHRAE Standard 55 shivering coefficient (W/(m²·K²)): 19.4.</summary>
    public static readonly Fraction GaggeCshiv = Fraction.Of(19.4);

    /// <summary>Persisted Gagge dynamic vasoconstricted shell mass fraction in [0.10, 0.35].</summary>
    internal Fraction ShellAlphaFrac
    {
        get => _shellAlphaFrac;
        set => _shellAlphaFrac = value.LimitTo(MinShellAlphaFrac, MaxShellAlphaFrac);
    }

    // --- last-step telemetry (derived each tick)
    public PowerW LastShiveringWatts { get; private set; } = PowerW.Zero;
    public VolumeRateLPerHour LastSweatRate { get; private set; } = VolumeRateLPerHour.Zero;
    public Fraction LastSweatRateLPerHour => LastSweatRate.LitresPerHour();
    public PowerW LastMetabolicHeatWatts { get; private set; } = PowerW.Zero;
    public PowerW LastDryHeatLossWatts { get; private set; } = PowerW.Zero;
    public PowerW LastEvapHeatLossWatts { get; private set; } = PowerW.Zero;
    public PowerW LastRespHeatLossWatts { get; private set; } = PowerW.Zero;

    /// <summary>Core temperature setpoint with modest circadian rhythm (±0.3 °C;
    /// nadir ~04:00, peak ~17:00; Kräuchi &amp; Wirz-Justice).</summary>
    public static TempC CoreSetpointAt(HourOfDay? Phase)
        => Phase is null
            ? NeutralCoreTempC
            : TempC.C(NeutralCoreTempC.Celsius() + Fraction.Of(0.30) * BodyRhythm.CosineAt(Phase.Value));

    /// <summary>Computes shivering power using the Gagge (1971) / ASHRAE Standard 55
    /// multiplicative core-skin cold signal, capping the drive to MaxShiveringWatts
    /// BEFORE applying CNS cold failure (32.5 -> 30.5 °C), bonk fuel attenuation,
    /// and dynamic exercise inhibition (Hong &amp; Nadel 1979).</summary>
    public PowerW ShiveringWattsNow(bool OutOfFuel, HourOfDay? Phase = null, PowerW ExerciseWatts = default, bool Sleeping = false)
        => ComputeShiveringWatts(CoreTempC, SkinTempC, CoreSetpointAt(Phase), OutOfFuel, ExerciseWatts, Sleeping);

    internal void RestoreShiveringTelemetry(bool OutOfFuel, HourOfDay? Phase)
        => LastShiveringWatts = ShiveringWattsNow(OutOfFuel, Phase);

    private static PowerW ComputeShiveringWatts(TempC Core, TempC Skin,
        TempC SetCore, bool OutOfFuel, PowerW ExerciseWatts, bool Sleeping = false)
    {
        // Peripheral cold thermoreceptors initiate shivering once skin falls below 28.8 °C
        // awake (27.8 °C asleep; Parmeggiani 2003, Tikuisis & Giesbrecht 1999), strictly
        // inhibited whenever core temperature is at or above SetCore (Benzinger 1969), while
        // core cooling below SetCore - 0.55 °C drives the full Gagge core-skin response.
        TempC PeriphThresholdC = Sleeping ? TempC.C(27.8) : TempC.C(28.8);
        Fraction PeriphCold = (PeriphThresholdC - Skin).Max(Fraction.Zero);
        Fraction CoreWarmInhib = ((SetCore.Celsius() - Core.Celsius()) / Fraction.Of(0.30))
            .Limit01();
        PowerW PeriphDriveW = PeripheralShiverMaxWatts
            * ((Fraction.One - (-PeriphCold / Fraction.Of(11.0)).Exp()) * CoreWarmInhib);

        TempC ShiverThresholdC = SetCore - Fraction.Of(0.55);
        Fraction CoreCold = (ShiverThresholdC - Core).Max(Fraction.Zero);
        Fraction SkinCold = (TempC.C(34.1) - Skin).Max(Fraction.Zero);
        PowerW CoreSkinDriveW = CoreCold > Fraction.Zero && SkinCold > Fraction.Zero
            ? PowerW.W(BodySurfaceAreaM2 * GaggeCshiv * CoreCold * SkinCold)
            : PowerW.Zero;

        PowerW DriveW = PeriphDriveW + CoreSkinDriveW;
        if (DriveW <= PowerW.Zero) return PowerW.Zero;

        // Cap physiological drive FIRST, then apply CNS hypothermia failure, bonk cut,
        // and dynamic exercise shivering inhibition so none of them can be defeated by clamping.
        PowerW CappedDriveW = PowerW.Min(DriveW, MaxShiveringWatts);

        Fraction ColdFailureScale = Core < TempC.C(32.5)
            ? ((Core - TempC.C(30.5)) / Fraction.Of(2.0)).Limit01()
            : Fraction.One;
        Fraction FuelScale = OutOfFuel ? Fraction.Of(0.55) : Fraction.One;
        // Vigorous dynamic exercise progressively suppresses shivering (Hong & Nadel 1979).
        PowerW ExerciseThresholdW = PowerW.W(Fraction.Of(220.0));
        Fraction ExerciseInhib = ExerciseWatts > ExerciseThresholdW
            ? (Fraction.One - (ExerciseWatts - ExerciseThresholdW).W() / Fraction.Of(480.0)).Limit01()
            : Fraction.One;

        return CappedDriveW * (ColdFailureScale * FuelScale * ExerciseInhib);
    }

    /// <summary>Thermal multiplier on aerobic ceiling / sustainable pace:
    /// drops in hyperthermia (&gt; 38.2 °C; Nybo et al. 2014) and hypothermia (&lt; 35.5 °C).</summary>
    public Fraction ThermalPerformanceMultiplier()
    {
        if (CoreTempC > HeatStrainStartC)
            return (Fraction.One - Fraction.Of(0.22) * (CoreTempC - HeatStrainStartC))
                .LimitTo(Fraction.Of(0.30), Fraction.One);
        TempC HypoStartC = TempC.C(35.5);
        if (CoreTempC < HypoStartC)
            return (Fraction.One - Fraction.Of(0.20) * (HypoStartC - CoreTempC))
                .LimitTo(Fraction.Of(0.25), Fraction.One);
        return Fraction.One;
    }

    /// <summary>Cold hands/skin dexterity penalty on strength/carry when skin or core is cold.</summary>
    public Fraction ColdGripMultiplier()
    {
        if (SkinTempC >= TempC.C(24.0) && CoreTempC >= MildHypothermiaC)
            return Fraction.One;
        Fraction SkinDrop = (Fraction.Of(24.0) - SkinTempC.Celsius()).Max(Fraction.Zero)
            * Fraction.Of(0.03);
        Fraction CoreDrop = (MildHypothermiaC.Celsius() - CoreTempC.Celsius()).Max(Fraction.Zero)
            * Fraction.Of(0.12);
        return (Fraction.One - SkinDrop - CoreDrop).LimitTo(Fraction.Of(0.40), Fraction.One);
    }

    /// <summary>Plain-English felt description of thermal state, or null when comfortable.</summary>
    public string? ThermalFeltWord()
    {
        TempC Core = CoreTempC;
        TempC Skin = SkinTempC;
        PowerW ShiverW = LastShiveringWatts;
        VolumeRateLPerHour SweatRate = LastSweatRate;

        if (Core >= TempC.C(40.2))
            return "heatstroke — dangerously overheated";
        if (Core >= TempC.C(39.2))
            return "severely overheated — drenched in sweat";
        if (Core >= TempC.C(38.3))
            return "overheated — sweating heavily";
        if (Core <= TempC.C(30.55))
            return "severe hypothermia — shivering stopped, foggy";
        if (Core <= TempC.C(32.0))
            return ShiverW >= PowerW.W(Fraction.Of(20.0))
                ? "severe hypothermia — shivering failing, foggy"
                : "severe hypothermia — deeply chilled, foggy";
        if (Core <= TempC.C(34.0))
            return ShiverW >= PowerW.W(Fraction.Of(60.0))
                ? "hypothermic — shivering violently, clumsy"
                : "hypothermic — deeply chilled, clumsy";
        if (Core <= TempC.C(35.4) || ShiverW >= PowerW.W(Fraction.Of(180.0)))
        {
            if (ShiverW < PowerW.W(Fraction.Of(35.0)))
                return Skin <= TempC.C(24.5) ? "bitterly cold — hands numb" : "cold";
            return Skin <= TempC.C(24.5)
                ? "bitterly cold, hands numb — shivering hard"
                : "cold — shivering hard";
        }
        if (Core <= TempC.C(36.2) || ShiverW >= PowerW.W(Fraction.Of(50.0)))
        {
            if (ShiverW < PowerW.W(Fraction.Of(25.0)))
                return Skin <= TempC.C(24.5) ? "bitterly cold — hands numb" : "chilled";
            return Skin <= TempC.C(24.5)
                ? "bitterly cold, hands numb — shivering"
                : "chilled — shivering";
        }
        if (Skin <= TempC.C(24.5))
            return ShiverW >= PowerW.W(Fraction.Of(25.0))
                ? "bitterly cold, hands numb — shivering"
                : "bitterly cold — hands numb";
        if (Skin <= TempC.C(28.5))
            return ShiverW >= PowerW.W(Fraction.Of(20.0))
                ? "cold — light shivering"
                : "cold";
        if (Skin <= TempC.C(31.0))
            return ShiverW >= PowerW.W(Fraction.Of(15.0))
                ? "chilly — light shivering"
                : "chilly";
        if (Core >= TempC.C(37.9) && SweatRate > VolumeRateLPerHour.LPerHour(0.45))
            return "hot and sweating heavily";
        if (Core >= TempC.C(37.6) && SweatRate > VolumeRateLPerHour.LPerHour(0.25))
            return "warm and sweating";
        return null;
    }

    /// <summary>
    /// Integrates core temperature, skin temperature, clothing wetness, sweat output,
    /// and respiratory/insensible water losses over one tick.
    /// <paramref name="SignedExternalWorkWatts"/> is positive uphill (leaving the body)
    /// and negative downhill (eccentric braking work dissipated as muscle heat).
    /// </summary>
    public ThermalStepResult Step(
        PowerW TotalMetabolicWatts,
        Fraction SignedExternalWorkWatts,
        PowerW ShiveringWatts,
        PowerW ExerciseWatts,
        bool OutOfFuel,
        MassKg BodyMassKg,
        SpeedMps WalkingSpeedMps,
        bool Sleeping,
        EnvironmentState Env,
        ClothingState Clothing,
        Fraction SweatHydrationScale,
        HourOfDay? Phase,
        WorldHours ElapsedWorldHours)
    {
        WorldSeconds TotalSec = ElapsedWorldHours.ToWorldSeconds();
        if (TotalSec <= WorldSeconds.Zero)
            return new ThermalStepResult(VolumeL.Zero, VolumeL.Zero, VolumeL.Zero, PowerW.Zero);

        int Substeps = TotalSec > MaxSubstepSec
            ? ModelMath.CeilingSubsteps(TotalSec / MaxSubstepSec, MaxSubstepsPerCall)
            : 1;

        WorldSeconds DtSec = WorldSeconds.Seconds(TotalSec.Seconds() / Fraction.Of(Substeps));
        WorldHours DtHours = DtSec.ToHours();

        Fraction Bsa = BodySurfaceAreaM2;
        Fraction EffectiveBsa = Sleeping ? Bsa * Fraction.Of(0.85) : Bsa;
        TempC SetCore = CoreSetpointAt(Phase);
        Fraction AmbientC = Env.AmbientTempC.Celsius();
        Fraction Rh = Env.RelativeHumidityFrac.Limit01();
        Fraction Solar = Sleeping ? Fraction.Zero : Env.SolarRadiationWPerM2.Max(Fraction.Zero);
        Fraction Precip = Env.PrecipitationFrac.Limit01();

        if (_cachedAmbC != Env.AmbientTempC)
        {
            _cachedAmbC = Env.AmbientTempC;
            _cachedAmbSatKpa = TetensKpa(Env.AmbientTempC);
        }
        Fraction AmbientVaporKpa = _cachedAmbSatKpa * Rh;

        SpeedMps WindMps = SpeedMps.Max(SpeedMps.Zero, Env.WindSpeedMps);
        SpeedMps WalkMps = SpeedMps.Max(SpeedMps.Zero, WalkingSpeedMps);
        SpeedMps RelAirMps = SpeedMps.Mps(WindMps.Mps() + Fraction.Of(0.75) * WalkMps.Mps());
        if (_cachedRelAirMps != RelAirMps)
        {
            _cachedRelAirMps = RelAirMps;
            _cachedHc = (Fraction.Of(8.3) * RelAirMps.Mps().Pow(Fraction.Of(0.60)))
                .Max(Fraction.Of(3.1));
        }
        // Barometric altitude scaling (design/body-design.md, design/vitals-systems-design.md):
        // h_c(P) = h_{c,0} * (P / P_0)^0.55, L_R(P) = 16.5 * (P_0 / P) K/kPa.
        Fraction PressureRatio = (Env.StationPressureKpa.Kpa()
            / EnvironmentState.StandardSeaLevelPressureKpa.Kpa())
            .LimitTo(Fraction.Of(0.25), Fraction.Of(1.15));
        Fraction Hc = _cachedHc * PressureRatio.Pow(Fraction.Of(0.55));
        Fraction LewisEffKPerKpa = LewisKPerKpa / PressureRatio;
        Fraction HTotal = Hc + Fraction.Of(4.7);
        Fraction Ia = Fraction.One / HTotal;
        // ISO 7933 upright human solar load: absorptance (~0.68) * projected area (~0.32) ≈ 0.22.
        Fraction OperativeC = AmbientC + Solar * Fraction.Of(0.22) / HTotal;

        ThermalInsulationClo DryClo = Clothing.DryInsulation;
        Fraction Waterproof = Clothing.WaterproofFrac.Limit01();
        Fraction Wetness = Clothing.WetnessFrac.Limit01();
        Fraction WindCut = Clothing.WindCutFor(RelAirMps);
        Fraction PermeationIdx = (Fraction.Of(0.52) - Fraction.Of(0.30) * Waterproof)
            .LimitTo(Fraction.Of(0.20), Fraction.Of(0.55));

        TempC Core = CoreTempC;
        TempC Skin = SkinTempC;

        VolumeL AccumSweatL = VolumeL.Zero;
        VolumeL AccumRespWaterL = VolumeL.Zero;
        VolumeL AccumInsensibleL = VolumeL.Zero;
        PowerW AccumShiverW = PowerW.Zero;
        Fraction LastDryW = Fraction.Zero;
        Fraction LastEvapW = Fraction.Zero;
        Fraction LastRespW = Fraction.Zero;
        VolumeRateLPerHour LastSweat = VolumeRateLPerHour.Zero;
        PowerW LastSubShiverW = ShiveringWatts;

        // Physical Lewis-relation clothing drying: mid-garment vapor pressure deficit
        // across outer garment + air-layer evaporative resistance divided by garment water
        // capacity (1.8 L; ISO 7933 / Havenith et al. 1999), with smooth freezing transition
        // across [-2, 0] °C toward ice sublimation (2,834 kJ/kg, 0.25x diffusivity).
        bool HasClothing = DryClo > ThermalInsulationClo.Clo(0.01);
        Fraction RainWetPerH = HasClothing
            ? Precip * (Fraction.One - Waterproof) * Fraction.Of(0.55)
            : Fraction.Zero;
        Fraction GarmentCapL = GarmentWaterCapacityL.Litres();
        Fraction TotalBodyHeatCap = BodyMassKg.Kg() * TissueSpecificHeatJPerKgK;
        Fraction Alpha = _shellAlphaFrac;
        Fraction MuscleExp = (-(DtSec / MuscleHeatTransportTauSec)).Exp();
        EnergyJ MuscleQ = MuscleHeatBufferJ;
        PowerW BasalCoreW = Sleeping ? PowerW.W(Fraction.Of(75.0)) : PowerW.W(Fraction.Of(105.0));
        // Curled/sheltered sleeping posture with light bedding adds still-air boundary
        // insulation (+1.15 clo -> ~2.10 clo total; thermoneutral at 20 °C per Lin & Deng 2008).
        ThermalInsulationClo SleepCloBonus = Sleeping
            ? ThermalInsulationClo.Clo(1.15)
            : ThermalInsulationClo.Zero;

        for (int StepIndex = 0; StepIndex < Substeps; StepIndex++)
        {
            ThermalInsulationClo EffClo = ClothingState.ApplyInsulationLosses(
                DryClo + SleepCloBonus, WindCut, Wetness);
            Fraction EffCloVal = EffClo.InsulationClo();
            Fraction Icl = EffCloVal * CloToM2KPerW;
            Fraction Fcl = Fraction.One + Fraction.Of(0.31) * EffCloVal;
            Fraction DryCond = EffectiveBsa / (Icl + Ia / Fcl);

            // Live shivering inside each substep with identical ColdFail, FuelScale, and ExerciseInhib.
            PowerW SubShiverW = ComputeShiveringWatts(Core, Skin, SetCore, OutOfFuel, ExerciseWatts, Sleeping);
            AccumShiverW += SubShiverW;

            Fraction WarmSignal = (Core - SetCore).Max(Fraction.Zero);
            Fraction ColdSignal = (NeutralSkinTempC - Skin).Max(Fraction.Zero);
            Fraction Skbf = (Fraction.Of(6.3) + GaggeCdil * WarmSignal)
                / (Fraction.One + GaggeCstr * ColdSignal);
            Skbf = (Skbf * (Fraction.Of(0.50) + Fraction.Of(0.50) * SweatHydrationScale))
                .LimitTo(Fraction.Of(0.5), GaggeMaxSkbf);

            // Standard Gagge (1971) dynamic vasoconstricted shell mass fraction applied strictly
            // to thermal capacitances; core-to-skin heat transfer occurs exclusively through CoreToSkin.
            Alpha = (Fraction.Of(0.0418) + Fraction.Of(0.745) / (Skbf + Fraction.Of(0.585)))
                .LimitTo(MinShellAlphaFrac, MaxShellAlphaFrac);
            Fraction CcDt = TotalBodyHeatCap * (Fraction.One - Alpha) / DtSec.Seconds();
            Fraction CsDt = TotalBodyHeatCap * Alpha / DtSec.Seconds();

            // Gagge passive tissue conductance + active skin blood flow + shivering muscle
            // perfusion conductance (0.032 W/K per W shivering; design/vitals-systems-design.md).
            Fraction CoreToSkin = Bsa * (Fraction.Of(5.28) + Fraction.Of(1.163) * Skbf)
                + Fraction.Of(0.032) * SubShiverW.W();

            // Gross metabolic power drives respiratory heat/water (scaled by air density P / P_0);
            // thermal heat subtracts signed external work (positive uphill leaves body; negative downhill adds eccentric heat).
            PowerW SubGrossMetW = PowerW.Max(PowerW.Zero, TotalMetabolicWatts - ShiveringWatts + SubShiverW);
            Fraction SubThermalMetW = (SubGrossMetW.W() - SignedExternalWorkWatts).Max(Fraction.Zero);
            Fraction SubRespSensibleW = Fraction.Of(0.0014) * SubGrossMetW.W() * (Fraction.Of(34.0) - AmbientC) * PressureRatio;
            Fraction SubRespLatentW = (Fraction.Of(0.0173) * SubGrossMetW.W()
                * (Fraction.Of(5.87) - AmbientVaporKpa) * PressureRatio).Max(Fraction.Zero);
            Fraction SubRespW = SubRespSensibleW + SubRespLatentW;
            AccumRespWaterL += VolumeL.L(SubRespLatentW * DtSec.Seconds() / LatentHeatJPerL);

            // Shivering heat splits 65% central core / 35% peripheral muscle shell (design/vitals-systems-design.md).
            Fraction ShellShiverW = (Fraction.Of(0.35) * SubShiverW.W()).Min(SubThermalMetW);
            Fraction CoreMetW = SubThermalMetW - ShellShiverW;

            // Buffer supra-basal exercise muscle heat through the working-muscle thermal
            // reservoir (tau = 180 s; Kenny et al. 2003), strictly conserving total body enthalpy
            // (CoreMetW * DtSec == DeliveredCoreMetW * DtSec + DeltaMuscleQ).
            Fraction SupraBasalExerciseW = (CoreMetW - BasalCoreW.W())
                .Min((ExerciseWatts.W() - BasalCoreW.W()).Max(Fraction.Zero))
                .Max(Fraction.Zero);
            EnergyJ NextMuscleQ = EnergyJ.J(
                MuscleQ.J() * MuscleExp
                + SupraBasalExerciseW * MuscleHeatTransportTauSec.Seconds() * (Fraction.One - MuscleExp));
            Fraction DeliveredExerciseW = (MuscleQ.J() + SupraBasalExerciseW * DtSec.Seconds() - NextMuscleQ.J())
                / DtSec.Seconds();
            MuscleQ = EnergyJ.J(NextMuscleQ.J().Max(Fraction.Zero));
            Fraction DeliveredCoreMetW = (CoreMetW - SupraBasalExerciseW) + DeliveredExerciseW;

            Fraction VaporGradKpa = (TetensKpa(Skin) - AmbientVaporKpa).Max(Fraction.Zero);
            Fraction RTotalEvap = (Icl / (LewisEffKPerKpa * PermeationIdx))
                + (Fraction.One / (LewisEffKPerKpa * Hc * Fcl));
            Fraction EMaxW = EffectiveBsa * VaporGradKpa / RTotalEvap;

            Fraction SkinWarm = (Skin - NeutralSkinTempC).Max(Fraction.Zero);
            Fraction BodyWarm = (Fraction.Of(0.90) * WarmSignal + Fraction.Of(0.10) * SkinWarm).Max(Fraction.Zero);
            VolumeRateLPerHour SweatRate = VolumeRateLPerHour.Zero;
            if (BodyWarm > Fraction.Zero)
            {
                Fraction SkinExp = (((Skin - NeutralSkinTempC) / Fraction.Of(10.7))
                    .LimitTo(Fraction.Of(-2.0), Fraction.Of(1.5))).Exp();
                Fraction RawSweatLPerH = (GaggeCsw * BodyWarm * SkinExp * SweatHydrationScale * Bsa
                    / Fraction.Of(1000.0)).LimitTo(Fraction.Zero, MaxSweatRateLPerHour.LitresPerHour());
                SweatRate = VolumeRateLPerHour.LPerHour(RawSweatLPerH);
            }
            Fraction SweatPotW = SweatRate.LitresPerHour() * LatentHeatJPerL / Fraction.Of(3600.0);

            // Exact Gagge partition: regulatory sweat evaporates first, insensible diffusion
            // acts only on the dry skin fraction (0 W when EMaxW == 0 at 100% RH).
            Fraction EvapSweatW = SweatPotW.Min(EMaxW);
            Fraction InsensibleW = (Fraction.Of(0.06) * (EMaxW - EvapSweatW).Max(Fraction.Zero))
                .Min(Fraction.Of(18.0));
            Fraction TotalEvapW = InsensibleW + EvapSweatW;

            AccumSweatL += SweatRate * DtHours;
            AccumInsensibleL += VolumeL.L(InsensibleW * DtSec.Seconds() / LatentHeatJPerL);

            // Outer-garment psychrometric evaporation: includes solar warming (OperativeC) and
            // body heat warming scaled by (1 - Rh) so moisture re-condenses in 100% RH fog while
            // drying cleanly in cool unsaturated air or sun, with smooth [-2, 0] °C freezing blend
            // and falling-rate wetness taper applied consistently to mass loss and skin cooling.
            Fraction OuterGarmentC = OperativeC
                + Fraction.Of(0.25) * (Skin.Celsius() - OperativeC) * (Fraction.One - Rh);
            Fraction MidSatKpa = TetensKpa(TempC.C(OuterGarmentC));
            Fraction MidVpdKpa = (MidSatKpa - AmbientVaporKpa).Max(Fraction.Zero);
            Fraction FrozenFrac = ((-OuterGarmentC) / Fraction.Of(2.0)).Limit01();
            Fraction DryLatentJPerL = LatentHeatJPerL
                + FrozenFrac * (SublimationHeatJPerKg - LatentHeatJPerL);
            Fraction FrozenDiffScale = Fraction.One - Fraction.Of(0.75) * FrozenFrac;
            Fraction GarmentEvapR = (Fraction.Of(0.5) * Icl / (LewisEffKPerKpa * PermeationIdx))
                + (Fraction.One / (LewisEffKPerKpa * Hc * Fcl));
            Fraction RInDry = Fraction.Of(0.5) * Icl;
            Fraction ROutDry = Fraction.Of(0.5) * Icl + (Fraction.One / (HTotal * Fcl));
            Fraction ClampedMidC = OuterGarmentC.Max(Fraction.Of(-80.0));
            Fraction Denom = ClampedMidC + Fraction.Of(237.3);
            Fraction SatSlopeKpaPerK = MidSatKpa * Fraction.Of(4098.17) / (Denom * Denom);
            Fraction PsychroScale = Fraction.One / (Fraction.One + SatSlopeKpaPerK * ROutDry / GarmentEvapR);
            Fraction NetDryVpdKpa = (MidVpdKpa - (TotalEvapW / EffectiveBsa) * GarmentEvapR).Max(Fraction.Zero);
            Fraction WetTaper = Wetness > Fraction.Zero
                ? (Wetness * Fraction.Of(1.5)).Min(Fraction.One)
                : Fraction.Zero;
            Fraction DryFluxW = WetTaper * (Fraction.One - Precip) * FrozenDiffScale * PsychroScale
                * EffectiveBsa * NetDryVpdKpa / GarmentEvapR;
            Fraction SkinEvapShare = ROutDry / (RInDry + ROutDry);
            Fraction GarmentEvapCoolW = DryFluxW * SkinEvapShare;

            Fraction A11 = CcDt + CoreToSkin;
            Fraction A22 = CsDt + CoreToSkin + DryCond;
            Fraction B1 = CcDt * Core.Celsius() + DeliveredCoreMetW - SubRespW;
            Fraction B2 = CsDt * Skin.Celsius() + ShellShiverW + DryCond * OperativeC - TotalEvapW - GarmentEvapCoolW;
            Fraction Det = A11 * A22 - CoreToSkin * CoreToSkin;

            Core = TempC.C(((B1 * A22 + CoreToSkin * B2) / Det)
                .LimitTo(Fraction.Of(24.0), Fraction.Of(44.0)));
            Skin = TempC.C(((A11 * B2 + B1 * CoreToSkin) / Det)
                .LimitTo(Fraction.Of(-2.0), Fraction.Of(45.0)));

            Fraction ExcessSweatW = (SweatPotW - EvapSweatW).Max(Fraction.Zero);
            Fraction SweatWetPerH = HasClothing
                ? (ExcessSweatW * Fraction.Of(3600.0) / LatentHeatJPerL) / GarmentCapL
                : Fraction.Zero;
            Fraction DryRatePerH = (DryFluxW * Fraction.Of(3600.0) / DryLatentJPerL) / GarmentCapL;
            Wetness = (Wetness + (RainWetPerH + SweatWetPerH - DryRatePerH) * DtHours.Hours()).Limit01();

            LastDryW = DryCond * (Skin.Celsius() - OperativeC);
            LastEvapW = TotalEvapW + GarmentEvapCoolW;
            LastRespW = SubRespW;
            LastSweat = SweatRate;
            LastSubShiverW = SubShiverW;
        }

        PowerW MeanShiverW = AccumShiverW / Fraction.Of(Substeps);
        CoreTempC = Core;
        SkinTempC = Skin;
        _shellAlphaFrac = Alpha;
        MuscleHeatBufferJ = MuscleQ;
        Clothing.WetnessFrac = Wetness;

        LastShiveringWatts = LastSubShiverW;
        LastMetabolicHeatWatts = PowerW.W(
            ((TotalMetabolicWatts - ShiveringWatts + LastSubShiverW).W() - SignedExternalWorkWatts)
                .Max(Fraction.Zero));
        LastDryHeatLossWatts = PowerW.W(LastDryW);
        LastEvapHeatLossWatts = PowerW.W(LastEvapW);
        LastRespHeatLossWatts = PowerW.W(LastRespW);
        LastSweatRate = LastSweat;

        return new ThermalStepResult(
            AccumSweatL,
            AccumRespWaterL,
            AccumInsensibleL,
            MeanShiverW);
    }

    private static Fraction TetensKpa(TempC Temp)
    {
        Fraction T = Temp.Celsius().Max(Fraction.Of(-80.0));
        return Fraction.Of(0.61078) * (Fraction.Of(17.27) * T / (T + Fraction.Of(237.3))).Exp();
    }

    public void CopyFrom(ThermalState Other)
    {
        CoreTempC = Other.CoreTempC;
        SkinTempC = Other.SkinTempC;
        _shellAlphaFrac = Other._shellAlphaFrac;
        MuscleHeatBufferJ = Other.MuscleHeatBufferJ;
        LastShiveringWatts = Other.LastShiveringWatts;
        LastSweatRate = Other.LastSweatRate;
        LastMetabolicHeatWatts = Other.LastMetabolicHeatWatts;
        LastDryHeatLossWatts = Other.LastDryHeatLossWatts;
        LastEvapHeatLossWatts = Other.LastEvapHeatLossWatts;
        LastRespHeatLossWatts = Other.LastRespHeatLossWatts;
    }
}

internal readonly record struct ThermalStepResult(
    VolumeL SweatLossL,
    VolumeL RespiratoryWaterLossL,
    VolumeL InsensibleWaterLossL,
    PowerW ShiveringWatts);
