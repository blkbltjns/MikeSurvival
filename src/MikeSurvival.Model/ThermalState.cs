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
    public static readonly Fraction GarmentWaterCapacityL = Fraction.Of(1.8);
    /// <summary>[V] Lewis relation constant for air (°C/kPa): 16.5 (ISO 7933 / ASHRAE).</summary>
    public static readonly Fraction LewisKPerKpa = Fraction.Of(16.5);
    /// <summary>[V] Sustained maximum whole-body sweat rate (L/h): 1.5 (typical range
    /// 0.5-2.0 L/h; Baker 2017, Sawka et al. 2007).</summary>
    public static readonly Fraction MaxSweatRateLPerHour = Fraction.Of(1.5);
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
    /// <summary>[V] Fixed Gagge/Stolwijk shell mass fraction (10% skin+subcutis / 90% core;
    /// Stolwijk &amp; Hardy 1966 / Gagge 1971 neutral split), preserving exact two-node enthalpy
    /// conservation without instantaneous mass-mixing surface temperature artifacts.</summary>
    public static readonly Fraction ShellMassFrac = Fraction.Of(0.10);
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

    private static readonly Fraction MaxSubstepSec = Fraction.Of(30.0);
    private const int MaxSubstepsPerCall = 1440;

    // --- persisted state
    public TempC CoreTempC { get; internal set; } = NeutralCoreTempC;
    public TempC SkinTempC { get; internal set; } = NeutralSkinTempC;
    /// <summary>Excess exercise heat transiently stored in active skeletal muscle (J)
    /// awaiting venous return to the central core (conserves first-law body enthalpy).</summary>
    public EnergyJ MuscleHeatBufferJ { get; internal set; } = EnergyJ.J(Fraction.Zero);

    // --- cached environmental derivatives (pure optimization, never persisted)
    private double _cachedAmbC = double.NaN;
    private double _cachedAmbSatKpa;
    private double _cachedRelAir = double.NaN;
    private double _cachedHc;

    /// <summary>[V] Gagge 1971 / ASHRAE Standard 55 shivering coefficient (W/(m²·K²)): 19.4.</summary>
    public static readonly Fraction GaggeCshiv = Fraction.Of(19.4);

    /// <summary>Persisted shell mass fraction (constant 0.10 in the fixed-node model).</summary>
    internal Fraction ShellAlphaFrac
    {
        get => ShellMassFrac;
        set { _ = value; }
    }

    // --- last-step telemetry (derived each tick)
    public PowerW LastShiveringWatts { get; private set; } = PowerW.Zero;
    public Fraction LastSweatRateLPerHour { get; private set; } = Fraction.Zero;
    public PowerW LastMetabolicHeatWatts { get; private set; } = PowerW.Zero;
    public PowerW LastDryHeatLossWatts { get; private set; } = PowerW.Zero;
    public PowerW LastEvapHeatLossWatts { get; private set; } = PowerW.Zero;
    public PowerW LastRespHeatLossWatts { get; private set; } = PowerW.Zero;

    /// <summary>Core temperature setpoint with modest circadian rhythm (±0.3 °C;
    /// nadir ~04:00, peak ~17:00; Kräuchi &amp; Wirz-Justice).</summary>
    public static TempC CoreSetpointAt(HourOfDay? Phase)
    {
        if (Phase is null) return NeutralCoreTempC;
        double Angle = 2.0 * System.Math.PI
            * (Phase.Value.Hours().ToDisplayDouble() - 17.0) / 24.0;
        return TempC.C(37.0 + 0.30 * System.Math.Cos(Angle));
    }

    /// <summary>Computes shivering power using the Gagge (1971) / ASHRAE Standard 55
    /// multiplicative core-skin cold signal, capping the drive to MaxShiveringWatts
    /// BEFORE applying CNS cold failure (32.5 -> 30.5 °C), bonk fuel attenuation,
    /// and dynamic exercise inhibition (Hong &amp; Nadel 1979).</summary>
    public PowerW ShiveringWattsNow(bool OutOfFuel, HourOfDay? Phase = null, PowerW ExerciseWatts = default, bool Sleeping = false)
    {
        double Core = CoreTempC.Celsius().ToDisplayDouble();
        double Skin = SkinTempC.Celsius().ToDisplayDouble();
        double SetCore = CoreSetpointAt(Phase).Celsius().ToDisplayDouble();
        return PowerW.W(Fraction.Of(ComputeShiveringWatts(
            Core, Skin, SetCore, OutOfFuel, ExerciseWatts.W().ToDisplayDouble(), Sleeping)));
    }

    internal void RestoreShiveringTelemetry(bool OutOfFuel, HourOfDay? Phase)
        => LastShiveringWatts = ShiveringWattsNow(OutOfFuel, Phase);

    private static double ComputeShiveringWatts(double Core, double Skin,
        double SetCore, bool OutOfFuel, double ExerciseW, bool Sleeping = false)
    {
        // Peripheral cold thermoreceptors initiate shivering once skin falls below 28.8 °C
        // awake (27.8 °C asleep; Parmeggiani 2003, Tikuisis & Giesbrecht 1999), inhibited
        // by central core warmth above SetCore (Benzinger 1969), while core cooling below
        // SetCore - 0.55 °C drives the full Gagge core-skin response.
        double PeriphThresholdC = Sleeping ? 27.8 : 28.8;
        double PeriphCold = System.Math.Max(0.0, PeriphThresholdC - Skin);
        double CoreWarmInhib = System.Math.Clamp((SetCore + 0.30 - Core) / 0.30, 0.0, 1.0);
        double PeriphDriveW = PeripheralShiverMaxWatts.W().ToDisplayDouble()
            * (1.0 - System.Math.Exp(-PeriphCold / 11.0)) * CoreWarmInhib;

        double ShiverThresholdC = SetCore - 0.55;
        double CoreCold = System.Math.Max(0.0, ShiverThresholdC - Core);
        double SkinCold = System.Math.Max(0.0, 34.1 - Skin);
        double CoreSkinDriveW = CoreCold > 0.0 && SkinCold > 0.0
            ? BodySurfaceAreaM2.ToDisplayDouble() * GaggeCshiv.ToDisplayDouble() * CoreCold * SkinCold
            : 0.0;

        double DriveW = PeriphDriveW + CoreSkinDriveW;
        if (DriveW <= 0.0) return 0.0;

        // Cap physiological drive FIRST, then apply CNS hypothermia failure, bonk cut,
        // and dynamic exercise shivering inhibition so none of them can be defeated by clamping.
        double CappedDriveW = System.Math.Min(DriveW, MaxShiveringWatts.W().ToDisplayDouble());

        double ColdFailureScale = Core < 32.5
            ? System.Math.Clamp((Core - 30.5) / 2.0, 0.0, 1.0)
            : 1.0;
        double FuelScale = OutOfFuel ? 0.55 : 1.0;
        // Vigorous dynamic exercise progressively suppresses shivering (Hong & Nadel 1979).
        double ExerciseInhib = ExerciseW > 220.0
            ? System.Math.Clamp(1.0 - (ExerciseW - 220.0) / 480.0, 0.0, 1.0)
            : 1.0;

        return CappedDriveW * ColdFailureScale * FuelScale * ExerciseInhib;
    }

    /// <summary>Thermal multiplier on aerobic ceiling / sustainable pace:
    /// drops in hyperthermia (&gt; 38.2 °C; Nybo et al. 2014) and hypothermia (&lt; 35.5 °C).</summary>
    public Fraction ThermalPerformanceMultiplier()
    {
        double Core = CoreTempC.Celsius().ToDisplayDouble();
        double HeatStart = HeatStrainStartC.Celsius().ToDisplayDouble();
        double Scale = 1.0;
        if (Core > HeatStart)
            Scale = System.Math.Clamp(1.0 - 0.22 * (Core - HeatStart), 0.30, 1.0);
        else if (Core < 35.5)
            Scale = System.Math.Clamp(1.0 - 0.20 * (35.5 - Core), 0.25, 1.0);
        return Fraction.Of(Scale);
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
        double Core = CoreTempC.Celsius().ToDisplayDouble();
        double Skin = SkinTempC.Celsius().ToDisplayDouble();
        double ShiverW = LastShiveringWatts.W().ToDisplayDouble();
        double SweatLPerH = LastSweatRateLPerHour.ToDisplayDouble();

        if (Core >= 40.2)
            return "heatstroke — dangerously overheated";
        if (Core >= 39.2)
            return "severely overheated — drenched in sweat";
        if (Core >= 38.3)
            return "overheated — sweating heavily";
        if (Core <= 30.55)
            return "severe hypothermia — shivering stopped, foggy";
        if (Core <= 32.0)
            return ShiverW >= 20.0
                ? "severe hypothermia — shivering failing, foggy"
                : "severe hypothermia — deeply chilled, foggy";
        if (Core <= 34.0)
            return ShiverW >= 60.0
                ? "hypothermic — shivering violently, clumsy"
                : "hypothermic — deeply chilled, clumsy";
        if (Core <= 35.4 || ShiverW >= 180.0)
        {
            if (ShiverW < 35.0)
                return Skin <= 24.5 ? "bitterly cold — hands numb" : "cold";
            return Skin <= 24.5
                ? "bitterly cold, hands numb — shivering hard"
                : "cold — shivering hard";
        }
        if (Core <= 36.2 || ShiverW >= 50.0)
        {
            if (ShiverW < 25.0)
                return Skin <= 24.5 ? "bitterly cold — hands numb" : "chilled";
            return Skin <= 24.5
                ? "bitterly cold, hands numb — shivering"
                : "chilled — shivering";
        }
        if (Skin <= 24.5)
            return ShiverW >= 25.0
                ? "bitterly cold, hands numb — shivering"
                : "bitterly cold — hands numb";
        if (Skin <= 28.5)
            return ShiverW >= 20.0
                ? "cold — light shivering"
                : "cold";
        if (Skin <= 31.0)
            return ShiverW >= 15.0
                ? "chilly — light shivering"
                : "chilly";
        if (Core >= 37.9 && SweatLPerH > 0.45)
            return "hot and sweating heavily";
        if (Core >= 37.6 && SweatLPerH > 0.25)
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
        double TotalSec = ElapsedWorldHours.Hours().ToDisplayDouble() * 3600.0;
        if (TotalSec <= 0.0)
            return new ThermalStepResult(VolumeL.Zero, VolumeL.Zero, VolumeL.Zero, PowerW.Zero);

        double MaxSub = MaxSubstepSec.ToDisplayDouble();
        int Substeps = TotalSec > MaxSub
            ? System.Math.Min(MaxSubstepsPerCall, (int)System.Math.Ceiling(TotalSec / MaxSub))
            : 1;

        double DtSec = TotalSec / Substeps;
        double DtHours = DtSec / 3600.0;

        double Bsa = BodySurfaceAreaM2.ToDisplayDouble();
        double EffectiveBsa = Sleeping ? Bsa * 0.85 : Bsa;
        double Mass = BodyMassKg.Kg().ToDisplayDouble();
        double SetCore = CoreSetpointAt(Phase).Celsius().ToDisplayDouble();
        double NeutralSkin = NeutralSkinTempC.Celsius().ToDisplayDouble();
        double AmbientC = Env.AmbientTempC.Celsius().ToDisplayDouble();
        double Rh = System.Math.Clamp(Env.RelativeHumidityFrac.ToDisplayDouble(), 0.0, 1.0);
        double Solar = Sleeping ? 0.0 : System.Math.Max(0.0, Env.SolarRadiationWPerM2.ToDisplayDouble());
        double Precip = System.Math.Clamp(Env.PrecipitationFrac.ToDisplayDouble(), 0.0, 1.0);

        if (AmbientC != _cachedAmbC)
        {
            _cachedAmbC = AmbientC;
            _cachedAmbSatKpa = TetensKpa(AmbientC);
        }
        double AmbientVaporKpa = _cachedAmbSatKpa * Rh;

        double WindMps = System.Math.Max(0.0, Env.WindSpeedMps.Mps().ToDisplayDouble());
        double WalkMps = System.Math.Max(0.0, WalkingSpeedMps.Mps().ToDisplayDouble());
        double RelAirMps = WindMps + 0.75 * WalkMps;
        if (RelAirMps != _cachedRelAir)
        {
            _cachedRelAir = RelAirMps;
            _cachedHc = System.Math.Max(3.1, 8.3 * System.Math.Pow(RelAirMps, 0.60));
        }
        double Hc = _cachedHc;
        double HTotal = Hc + 4.7;
        double Ia = 1.0 / HTotal;
        // ISO 7933 upright human solar load: absorptance (~0.68) * projected area (~0.32) ≈ 0.22.
        double OperativeC = AmbientC + Solar * 0.22 / HTotal;

        double DryClo = Clothing.DryInsulationClo.ToDisplayDouble();
        double Windproof = System.Math.Clamp(Clothing.WindproofFrac.ToDisplayDouble(), 0.0, 1.0);
        double Waterproof = System.Math.Clamp(Clothing.WaterproofFrac.ToDisplayDouble(), 0.0, 1.0);
        double Wetness = System.Math.Clamp(Clothing.WetnessFrac.ToDisplayDouble(), 0.0, 1.0);
        double WindCut = (1.0 - Windproof) * System.Math.Min(0.50, 0.05 * RelAirMps);
        double PermeationIdx = System.Math.Clamp(0.52 - 0.30 * Waterproof, 0.20, 0.55);

        double CoreC = CoreTempC.Celsius().ToDisplayDouble();
        double SkinC = SkinTempC.Celsius().ToDisplayDouble();
        double TotalMetW = TotalMetabolicWatts.W().ToDisplayDouble();
        double SignedExtW = SignedExternalWorkWatts.ToDisplayDouble();
        double ShiverW = ShiveringWatts.W().ToDisplayDouble();
        double ExerciseW = ExerciseWatts.W().ToDisplayDouble();
        double SweatHydr = SweatHydrationScale.ToDisplayDouble();
        double Latent = LatentHeatJPerL.ToDisplayDouble();
        double Lewis = LewisKPerKpa.ToDisplayDouble();
        double CloScale = CloToM2KPerW.ToDisplayDouble();
        double Cdil = GaggeCdil.ToDisplayDouble();
        double Cstr = GaggeCstr.ToDisplayDouble();
        double MaxSkbf = GaggeMaxSkbf.ToDisplayDouble();
        double Csw = GaggeCsw.ToDisplayDouble();
        double MaxSweat = MaxSweatRateLPerHour.ToDisplayDouble();

        double AccumSweatL = 0.0;
        double AccumRespWaterL = 0.0;
        double AccumInsensibleL = 0.0;
        double AccumShiverW = 0.0;
        double LastDryW = 0.0;
        double LastEvapW = 0.0;
        double LastRespW = 0.0;
        double LastSweatRate = 0.0;
        double LastSubShiverW = ShiverW;

        // Physical Lewis-relation clothing drying: mid-garment vapor pressure deficit
        // across outer garment + air-layer evaporative resistance divided by garment water
        // capacity (1.8 L; ISO 7933 / Havenith et al. 1999), with smooth freezing transition
        // across [-2, 0] °C toward ice sublimation (2,834 kJ/kg, 0.25x diffusivity).
        double RainWetPerH = DryClo > 0.01 ? Precip * (1.0 - Waterproof) * 0.55 : 0.0;
        double GarmentCapL = GarmentWaterCapacityL.ToDisplayDouble();
        double AlphaShell = ShellMassFrac.ToDisplayDouble();
        double TotalBodyHeatCap = Mass * TissueSpecificHeatJPerKgK.ToDisplayDouble();
        double CcDt = TotalBodyHeatCap * (1.0 - AlphaShell) / DtSec;
        double CsDt = TotalBodyHeatCap * AlphaShell / DtSec;
        double MuscleTauSec = MuscleHeatTransportTauSec.Seconds().ToDisplayDouble();
        double MuscleExp = System.Math.Exp(-DtSec / MuscleTauSec);
        double MuscleQ = MuscleHeatBufferJ.J().ToDisplayDouble();
        double BasalCoreW = Sleeping ? 75.0 : 105.0;
        // Curled/sheltered sleeping posture with light bedding adds still-air boundary
        // insulation (+1.15 clo -> ~2.10 clo total; thermoneutral at 20 °C per Lin & Deng 2008).
        double SleepCloBonus = Sleeping ? 1.15 : 0.0;

        for (int StepIndex = 0; StepIndex < Substeps; StepIndex++)
        {
            double EffClo = System.Math.Max(0.05,
                (DryClo + SleepCloBonus) * (1.0 - WindCut) * (1.0 - 0.65 * Wetness));
            double Icl = EffClo * CloScale;
            double Fcl = 1.0 + 0.31 * EffClo;
            double DryCond = EffectiveBsa / (Icl + Ia / Fcl);

            // Live shivering inside each substep with identical ColdFail, FuelScale, and ExerciseInhib.
            double SubShiverW = ComputeShiveringWatts(CoreC, SkinC, SetCore, OutOfFuel, ExerciseW, Sleeping);
            AccumShiverW += SubShiverW;

            double WarmSignal = System.Math.Max(0.0, CoreC - SetCore);
            double ColdSignal = System.Math.Max(0.0, NeutralSkin - SkinC);
            double Skbf = (6.3 + Cdil * WarmSignal) / (1.0 + Cstr * ColdSignal);
            Skbf = System.Math.Clamp(Skbf * (0.50 + 0.50 * SweatHydr), 0.5, MaxSkbf);
            // Gagge passive tissue conductance + active skin blood flow + shivering muscle
            // perfusion conductance (0.026 W/K per W shivering; Tikuisis & Giesbrecht 1999).
            double CoreToSkin = Bsa * (5.28 + 1.163 * Skbf) + 0.026 * SubShiverW;

            // Gross metabolic power drives respiratory heat/water; thermal heat subtracts signed
            // external work (positive uphill leaves body; negative downhill adds eccentric heat).
            double SubGrossMetW = System.Math.Max(0.0, TotalMetW - ShiverW + SubShiverW);
            double SubThermalMetW = System.Math.Max(0.0, SubGrossMetW - SignedExtW);
            double SubRespSensibleW = 0.0014 * SubGrossMetW * (34.0 - AmbientC);
            double SubRespLatentW = System.Math.Max(0.0, 0.0173 * SubGrossMetW * (5.87 - AmbientVaporKpa));
            double SubRespW = SubRespSensibleW + SubRespLatentW;
            AccumRespWaterL += SubRespLatentW * DtSec / Latent;

            // Shivering heat is generated in deep skeletal muscle (core node) and reaches
            // skin through tissue conductance CoreToSkin without heating cold epidermis directly.
            double ShellShiverW = 0.0;
            double CoreMetW = SubThermalMetW;

            // Buffer supra-basal exercise muscle heat through the working-muscle thermal
            // reservoir (tau = 180 s; Kenny et al. 2003), strictly conserving total body enthalpy
            // (CoreMetW * DtSec == DeliveredCoreMetW * DtSec + DeltaMuscleQ).
            double SupraBasalExerciseW = System.Math.Max(0.0,
                System.Math.Min(CoreMetW - BasalCoreW, System.Math.Max(0.0, ExerciseW - BasalCoreW)));
            double NextMuscleQ = MuscleQ * MuscleExp + SupraBasalExerciseW * MuscleTauSec * (1.0 - MuscleExp);
            double DeliveredExerciseW = (MuscleQ + SupraBasalExerciseW * DtSec - NextMuscleQ) / DtSec;
            MuscleQ = System.Math.Max(0.0, NextMuscleQ);
            double DeliveredCoreMetW = (CoreMetW - SupraBasalExerciseW) + DeliveredExerciseW;

            double VaporGradKpa = System.Math.Max(0.0, TetensKpa(SkinC) - AmbientVaporKpa);
            double RTotalEvap = (Icl / (Lewis * PermeationIdx)) + (1.0 / (Lewis * Hc * Fcl));
            double EMaxW = EffectiveBsa * VaporGradKpa / RTotalEvap;

            double SkinWarm = System.Math.Max(0.0, SkinC - NeutralSkin);
            double BodyWarm = System.Math.Max(0.0, 0.90 * WarmSignal + 0.10 * SkinWarm);
            double SweatRate = 0.0;
            if (BodyWarm > 0.0)
            {
                double SkinExp = System.Math.Exp(System.Math.Clamp((SkinC - NeutralSkin) / 10.7, -2.0, 1.5));
                SweatRate = System.Math.Clamp(
                    Csw * BodyWarm * SkinExp * SweatHydr * Bsa / 1000.0, 0.0, MaxSweat);
            }
            double SweatPotW = SweatRate * Latent / 3600.0;

            // Exact Gagge partition: regulatory sweat evaporates first, insensible diffusion
            // acts only on the dry skin fraction (0 W when EMaxW == 0 at 100% RH).
            double EvapSweatW = System.Math.Min(SweatPotW, EMaxW);
            double InsensibleW = System.Math.Min(18.0, 0.06 * System.Math.Max(0.0, EMaxW - EvapSweatW));
            double TotalEvapW = InsensibleW + EvapSweatW;

            AccumSweatL += SweatRate * DtHours;
            AccumInsensibleL += InsensibleW * DtSec / Latent;

            // Outer-garment psychrometric evaporation: includes solar warming (OperativeC) and
            // body heat warming scaled by (1 - Rh) so moisture re-condenses in 100% RH fog while
            // drying cleanly in cool unsaturated air or sun, with smooth [-2, 0] °C freezing blend
            // and falling-rate wetness taper applied consistently to mass loss and skin cooling.
            double OuterGarmentC = OperativeC + 0.25 * (SkinC - OperativeC) * (1.0 - Rh);
            double MidSatKpa = TetensKpa(OuterGarmentC);
            double MidVpdKpa = System.Math.Max(0.0, MidSatKpa - AmbientVaporKpa);
            double FrozenFrac = System.Math.Clamp((0.0 - OuterGarmentC) / 2.0, 0.0, 1.0);
            double DryLatentJPerL = Latent + FrozenFrac * (SublimationHeatJPerKg.ToDisplayDouble() - Latent);
            double FrozenDiffScale = 1.0 - 0.75 * FrozenFrac;
            double GarmentEvapR = (0.5 * Icl / (Lewis * PermeationIdx)) + (1.0 / (Lewis * Hc * Fcl));
            double RInDry = 0.5 * Icl;
            double ROutDry = 0.5 * Icl + (1.0 / (HTotal * Fcl));
            double ClampedMidC = System.Math.Max(-80.0, OuterGarmentC);
            double SatSlopeKpaPerK = MidSatKpa * 4098.17
                / ((ClampedMidC + 237.3) * (ClampedMidC + 237.3));
            double PsychroScale = 1.0 / (1.0 + SatSlopeKpaPerK * ROutDry / GarmentEvapR);
            double NetDryVpdKpa = System.Math.Max(0.0,
                MidVpdKpa - (TotalEvapW / EffectiveBsa) * GarmentEvapR);
            double WetTaper = Wetness > 0.0 ? System.Math.Min(Wetness * 1.5, 1.0) : 0.0;
            double DryFluxW = WetTaper * (1.0 - Precip) * FrozenDiffScale * PsychroScale
                * EffectiveBsa * NetDryVpdKpa / GarmentEvapR;
            double SkinEvapShare = ROutDry / (RInDry + ROutDry);
            double GarmentEvapCoolW = DryFluxW * SkinEvapShare;

            double A11 = CcDt + CoreToSkin;
            double A22 = CsDt + CoreToSkin + DryCond;
            double B1 = CcDt * CoreC + DeliveredCoreMetW - SubRespW;
            double B2 = CsDt * SkinC + ShellShiverW + DryCond * OperativeC - TotalEvapW - GarmentEvapCoolW;
            double Det = A11 * A22 - CoreToSkin * CoreToSkin;

            CoreC = System.Math.Clamp((B1 * A22 + CoreToSkin * B2) / Det, 24.0, 44.0);
            SkinC = System.Math.Clamp((A11 * B2 + B1 * CoreToSkin) / Det, -2.0, 45.0);

            double ExcessSweatW = System.Math.Max(0.0, SweatPotW - EvapSweatW);
            double SweatWetPerH = DryClo > 0.01 ? (ExcessSweatW * 3600.0 / Latent) / GarmentCapL : 0.0;
            double DryRatePerH = (DryFluxW * 3600.0 / DryLatentJPerL) / GarmentCapL;
            Wetness = System.Math.Clamp(
                Wetness + (RainWetPerH + SweatWetPerH - DryRatePerH) * DtHours, 0.0, 1.0);

            LastDryW = DryCond * (SkinC - OperativeC);
            LastEvapW = TotalEvapW + GarmentEvapCoolW;
            LastRespW = SubRespW;
            LastSweatRate = SweatRate;
            LastSubShiverW = SubShiverW;
        }

        double MeanShiverW = AccumShiverW / Substeps;
        CoreTempC = TempC.C(CoreC);
        SkinTempC = TempC.C(SkinC);
        MuscleHeatBufferJ = EnergyJ.J(Fraction.Of(MuscleQ));
        Clothing.WetnessFrac = Fraction.Of(Wetness);

        LastShiveringWatts = PowerW.W(Fraction.Of(LastSubShiverW));
        LastMetabolicHeatWatts = PowerW.W(Fraction.Of(
            System.Math.Max(0.0, TotalMetW - ShiverW + LastSubShiverW - SignedExtW)));
        LastDryHeatLossWatts = PowerW.W(Fraction.Of(LastDryW));
        LastEvapHeatLossWatts = PowerW.W(Fraction.Of(LastEvapW));
        LastRespHeatLossWatts = PowerW.W(Fraction.Of(LastRespW));
        LastSweatRateLPerHour = Fraction.Of(LastSweatRate);

        return new ThermalStepResult(
            VolumeL.L(AccumSweatL),
            VolumeL.L(AccumRespWaterL),
            VolumeL.L(AccumInsensibleL),
            PowerW.W(Fraction.Of(MeanShiverW)));
    }

    private static double TetensKpa(double TempCelsius)
    {
        double T = System.Math.Max(-80.0, TempCelsius);
        return 0.61078 * System.Math.Exp(17.27 * T / (T + 237.3));
    }

    public void CopyFrom(ThermalState Other)
    {
        CoreTempC = Other.CoreTempC;
        SkinTempC = Other.SkinTempC;
        MuscleHeatBufferJ = Other.MuscleHeatBufferJ;
        LastShiveringWatts = Other.LastShiveringWatts;
        LastSweatRateLPerHour = Other.LastSweatRateLPerHour;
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
