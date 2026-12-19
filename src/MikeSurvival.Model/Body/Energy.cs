using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace MikeSurvival.Model;

/// <summary>
/// The energy system constants surface — pure model, no engine or I/O
/// dependencies.
///
/// A two-compartment stamina model: each muscle group holds a finite
/// anaerobic reserve behind all-out effort, refilled on two timescales, under
/// a whole-body sustainable power limit (critical power) and a shared
/// working-muscle glycogen store.
///
/// Constants carry source tags: [V] verified against the cited primary
/// source, [T] from memory of the literature, unverified — verify against a
/// primary source before trusting, [D] design choice, science-silent,
/// [F] fitted to the cited measured points.
/// </summary>
public static class Energy
{
    // --- body reference and baseline aerobic capacities
    /// <summary>[D] Reference body mass (kg) — a chosen reference, not a
    /// measured population value.</summary>
    public static readonly MassKg ReferenceBodyMassKg = MassKg.Kg(80.0);

    /// <summary>[V] Reference VO2max (mL/kg/min). Untrained-male norms run
    /// 35–48 mL/kg/min at ages 18–30 (Shvartz &amp; Reibold 1990, Aviat Space
    /// Environ Med 61(1):3-11, PMID 2405832); 42 is the model's mid-band
    /// reference.</summary>
    public static readonly Fraction Vo2maxMlPerKgMin = Fraction.Of(42.0);

    /// <summary>Gross metabolic power from oxygen uptake: L/min O2 * 20.9 kJ/L,
    /// in watts.</summary>
    public static PowerW WattsFromVo2(Fraction vo2maxMlPerKgMin, MassKg bodyMassKg)
        => PowerW.W(bodyMassKg.Kg() * vo2maxMlPerKgMin * Fraction.Of(0.001) * Fraction.Of(20.9)
            * Fraction.Of(1000.0 / 60.0));

    // Multiplication order is deliberate; reordering shifts floating-point results.
    public static readonly PowerW Vo2maxWatts =
        WattsFromVo2(Vo2maxMlPerKgMin, ReferenceBodyMassKg);

    /// <summary>[D] Fresh sustainable power limit (critical power) as a share
    /// of maximal aerobic power (VO2max): 0.70, inside the published 60–80%
    /// band (Poole et al. 2016, Med Sci Sports Exerc 48(11):2320-34,
    /// PMID 27031742).</summary>
    public static readonly Fraction CriticalPowerShareOfVo2maxFrac = Fraction.Of(0.70);

    /// <summary>[D] Whole-body fresh critical power (W): 0.70 * Vo2maxWatts (~819.3 W).</summary>
    public static readonly PowerW CriticalPowerFreshWatts =
        Vo2maxWatts * CriticalPowerShareOfVo2maxFrac;

    /// <summary>[V] Active-rest cost floor as a fraction of VO2max power:
    /// 1 MET = 3.5 mL/kg/min = 8.33% of VO2max power at the 42 mL/kg/min
    /// reference (Compendium MET convention).</summary>
    public static readonly Fraction RestIntensityFrac = Fraction.Of(0.0833);

    /// <summary>[V] Reference 80 kg 1-MET resting metabolic floor (~97.5 W).</summary>
    public static readonly PowerW RestWatts = Vo2maxWatts * RestIntensityFrac;

    // --- reserves, limits, and allocations
    /// <summary>[D] Working-muscle glycogen out-of-fuel floor (20%).
    /// Depleted glycogen ending in collapse is the measured mechanism
    /// (Coyle, Coggan, Hemmert &amp; Ivy 1986, J Appl Physiol 61(1):165-72,
    /// PMID 3525502); the threshold itself is a modeling choice.</summary>
    public static readonly GlycogenPct OutOfFuelFloorPct = GlycogenPct.Pct(20.0);

    /// <summary>[D] Structural floor below which working-muscle glycogen cannot
    /// be oxidized (5%), approached asymptotically below 20%.</summary>
    public static readonly GlycogenPct GlycogenStructuralFloorPct = GlycogenPct.Pct(5.0);

    /// <summary>[D] Percentage-point taper span between the 20% out-of-fuel
    /// floor and the 5% structural glycogen floor (15 pts).</summary>
    internal static readonly PctPoints GlycogenTaperSpanPct =
        PctPoints.Points(OutOfFuelFloorPct.Percent() - GlycogenStructuralFloorPct.Percent());

    /// <summary>[D] Muscle glycogen level below which sustainable pace tapers
    /// smoothly toward <see cref="OutOfFuelPaceFrac"/> as fat oxidation takes
    /// over: 35%.</summary>
    public static readonly GlycogenPct LowGlycogenTaperStartPct = GlycogenPct.Pct(35.0);

    /// <summary>[D] Leg strength percent below which accumulated muscle
    /// weakness scales down sustainable walking pace (nonlinearly down to a
    /// 0.45 floor): 75%.</summary>
    public static readonly StrengthPct StrengthPaceTaperStartPct = StrengthPct.Pct(75.0);

    /// <summary>[D] Anaerobic reserve exhaustion threshold (2%). Exhaustion
    /// reads the reserve against this threshold directly.</summary>
    public static readonly ReserveTankPct ExhaustionEntryPct = ReserveTankPct.Pct(2.0);

    /// <summary>[D] Out-of-fuel speed fraction (0.35).</summary>
    public static readonly Fraction OutOfFuelPaceFrac = Fraction.Of(0.35);

    // --- fuel-ceiling ramp and low-fuel thresholds
    internal static readonly PctPoints MuscleFuelTaperSpanPct =
        PctPoints.Points(LowGlycogenTaperStartPct.Percent() - OutOfFuelFloorPct.Percent());
    internal static readonly GlycogenPct LowLiverUpperGlycogenPct = GlycogenPct.Pct(40.0);
    internal static readonly PctPoints LowLiverGlycogenSpanPct = PctPoints.Points(15.0);
    internal static readonly MassG LowLiverFloorMassG = MassG.G(5.0);
    internal static readonly MassG LowLiverSpanMassG = MassG.G(5.0);
    internal static readonly Fraction FuelDepletedCeilingFrac = Fraction.Of(0.42);
    internal static readonly Fraction PeakBurstVo2Ratio = Fraction.Of(1.65);
    internal static readonly Fraction FuelCeilingSpanRatio = PeakBurstVo2Ratio - FuelDepletedCeilingFrac;
    internal static readonly GlycogenPct LowFuelAlertGlycogenPct = GlycogenPct.Pct(30.0);

    // --- anaerobic reserve refill (Ferguson et al. 2010, PMID 20093659)
    public static readonly WorldSeconds ReserveRefillFastTauSec = WorldSeconds.Seconds(45.0);   // [F]
    public static readonly WorldSeconds ReserveRefillSlowTauSec = WorldSeconds.Seconds(550.0);  // [F]
    public static readonly Fraction ReserveRefillFastShareFrac = Fraction.Of(0.30);             // [F]
    public static readonly Fraction ReserveRefillSlowShareFrac = Fraction.Of(0.70);             // [F]

    /// <summary>[D] Metabolic anaerobic reserve (W') sizes: legs 44.2 kJ,
    /// arms 20 kJ, back 8 kJ (whole-body metabolic W' = 52 kJ from 13 kJ
    /// mechanical W' at efficiency ~0.25; Burnley, Davison &amp; Baker 2011,
    /// PMID 21552161; legs hold their 0.85 locomotion share).</summary>
    public static readonly IReadOnlyDictionary<GroupKind, EnergyJ> TankJ =
        new ReadOnlyDictionary<GroupKind, EnergyJ>(new Dictionary<GroupKind, EnergyJ>
        {
            [GroupKind.Legs] = EnergyJ.J(44200.0),
            [GroupKind.Arms] = EnergyJ.J(20000.0),
            [GroupKind.Back] = EnergyJ.J(8000.0),
        });

    /// <summary>[D] How an act's metabolic power splits across muscle groups by
    /// activity type: locomotion 85/5/10, pulling 45/30/25, hand carry 55/20/25,
    /// combat 40/35/25. Shares always sum to 1.0.</summary>
    public static readonly IReadOnlyDictionary<ActClass, (Fraction Legs, Fraction Arms, Fraction Back)> AllocationFrac =
        new ReadOnlyDictionary<ActClass, (Fraction Legs, Fraction Arms, Fraction Back)>(
            new Dictionary<ActClass, (Fraction Legs, Fraction Arms, Fraction Back)>
            {
                [ActClass.Locomotion] = (Fraction.Of(0.85), Fraction.Of(0.05), Fraction.Of(0.10)),
                [ActClass.Pulling] = (Fraction.Of(0.45), Fraction.Of(0.30), Fraction.Of(0.25)),
                [ActClass.HandCarry] = (Fraction.Of(0.55), Fraction.Of(0.20), Fraction.Of(0.25)),
                [ActClass.Fight] = (Fraction.Of(0.40), Fraction.Of(0.35), Fraction.Of(0.25)),
            });

    /// <summary>[D] Each muscle group's sustainable metabolic power limit:
    /// legs sit at 0.85 * whole-body critical power (~696.4 W), arms at 130 W
    /// gross metabolic (Dekerle et al. 2002 / Nakamura et al. 2008), back at
    /// 160 W gross metabolic.</summary>
    public static readonly IReadOnlyDictionary<GroupKind, PowerW> GroupLimitWatts =
        new ReadOnlyDictionary<GroupKind, PowerW>(new Dictionary<GroupKind, PowerW>
        {
            [GroupKind.Legs] = CriticalPowerFreshWatts * AllocationFrac[ActClass.Locomotion].Legs,
            [GroupKind.Arms] = PowerW.W(130.0),
            [GroupKind.Back] = PowerW.W(160.0),
        });

    /// <summary>[D] Reference force demands per group as a percent of fresh
    /// maximal voluntary contraction (MVC), anchored to surface EMG (Ericson
    /// 1986, Son 2013, Kao 2015, Ellestad 2024), joint moments (Grenier 2012,
    /// Xu 2025), and grip friction (Seo 2009).</summary>
    public static readonly IReadOnlyDictionary<DemandKind, (DemandPct Legs, DemandPct Arms, DemandPct Back)> DemandTablePct =
        new ReadOnlyDictionary<DemandKind, (DemandPct Legs, DemandPct Arms, DemandPct Back)>(
            new Dictionary<DemandKind, (DemandPct Legs, DemandPct Arms, DemandPct Back)>
            {
                [DemandKind.LevelWalk] = (DemandPct.Pct(5.0), DemandPct.Zero, DemandPct.Zero),
                [DemandKind.LoadedMarch25Kg] = (DemandPct.Pct(20.0), DemandPct.Zero, DemandPct.Zero),
                [DemandKind.LadderUp] = (DemandPct.Pct(20.0), DemandPct.Pct(25.0), DemandPct.Zero),
                [DemandKind.PullCart23Kg] = (DemandPct.Zero, DemandPct.Pct(21.0), DemandPct.Zero),
                [DemandKind.OneHandCarry20Kg] = (DemandPct.Zero, DemandPct.Pct(45.0), DemandPct.Zero),
                [DemandKind.FarmersCarry25Kg] = (DemandPct.Zero, DemandPct.Pct(55.0), DemandPct.Pct(15.0)),
                [DemandKind.LoadedCarriage] = (DemandPct.Zero, DemandPct.Zero, DemandPct.Pct(16.0)),
                [DemandKind.MultiDayFieldWork] = (DemandPct.Pct(13.9), DemandPct.Zero, DemandPct.Zero),
                [DemandKind.Fight] = (DemandPct.Pct(50.0), DemandPct.Zero, DemandPct.Pct(50.0)),
                [DemandKind.FightArms] = (DemandPct.Zero, DemandPct.Pct(60.0), DemandPct.Zero),
            });

    /// <summary>[D] Duty-cycle fraction applied to alternating one-hand carries
    /// while walking (0.40, top of Grimmer 2023's 22–34% stride-average band).
    /// Sustained motionless holds drain their full peak level.</summary>
    public static readonly Fraction AlternatingHandDutyFrac = Fraction.Of(0.40);

    // --- load thresholds
    /// <summary>[D] Pack mass at or above which locomotion dispatches as a
    /// loaded march rather than a day walk: 10 kg.</summary>
    public static readonly LoadKg LoadedMarchThresholdKg = LoadKg.Kg(10.0);

    /// <summary>[D] Heaviest load a fresh 80 kg baseline survivor can carry in
    /// one hand while walking: 26 kg (~57 lb; Liberty Mutual / NIOSH
    /// short-distance carry limits).</summary>
    public static readonly LoadKg FreshOneHandCarryMaxKg = LoadKg.Kg(26.0);

    // --- cross-group coupling (non-local muscle fatigue)
    /// <summary>[D] Base usable-reserve penalty transferred from one drained
    /// group to other groups before source-mass scaling: 0.38 (Amann 2013;
    /// Laginestra 2021).</summary>
    public static readonly CapacityFraction CouplingPenaltyFraction = CapacityFraction.Fraction(0.38);

    /// <summary>[D] Source-mass scaling on non-local fatigue: legs 1.0, back
    /// 0.6, arms 0.4.</summary>
    public static readonly IReadOnlyDictionary<GroupKind, Fraction> CouplingMassFrac =
        new ReadOnlyDictionary<GroupKind, Fraction>(new Dictionary<GroupKind, Fraction>
        {
            [GroupKind.Legs] = Fraction.Of(1.0),
            [GroupKind.Arms] = Fraction.Of(0.4),
            [GroupKind.Back] = Fraction.Of(0.6),
        });

    /// <summary>[D] Coupling decay countdown from the last trigger, in minutes.</summary>
    public static readonly WorldMinutes CouplingDecayMin = WorldMinutes.Minutes(15.0);
    /// <summary>[D] A second drained group adds half its own penalty.</summary>
    public static readonly Fraction CouplingAdditionalFrac = Fraction.Of(0.5);
    /// <summary>[D] Ceiling on total non-local coupling penalty.</summary>
    public static readonly CapacityFraction CouplingPenaltyMaxFrac = CapacityFraction.Fraction(0.60);
    /// <summary>[D] Reserve threshold triggering coupling (2%).</summary>
    public static readonly ReserveTankPct CouplingTriggerTankPct = ReserveTankPct.Pct(2.0);
    /// <summary>[D] Strength threshold triggering coupling (10%).</summary>
    public static readonly StrengthPct CouplingTriggerStrengthPct = StrengthPct.Pct(10.0);
    /// <summary>[D] Fresh muscle-group strength baseline (100%).</summary>
    public static readonly StrengthPct StrengthFreshPct = StrengthPct.Pct(100.0);

    // --- neuromuscular strength loss and recovery pools
    /// <summary>[D] Force-demand floor (12% MVC) where superlinear fatigue
    /// begins; acts at or below this floor stay available at any strength
    /// (Sjøgaard 1988, Rohmert 1960, Frey-Law 2012).</summary>
    public static readonly DemandPct StrengthFloorPct = DemandPct.Pct(12.0);
    /// <summary>[D] Superlinear strength-loss scale at 100% demand (1,200 pts/h).</summary>
    public static readonly PctPerHour StrengthYieldAtMaxPctPerHour = PctPerHour.PerHour(1200.0);
    /// <summary>[D] Exponent on the superlinear strength-loss curve (2.12).</summary>
    public static readonly Fraction StrengthYieldExponent = Fraction.Of(2.12);
    /// <summary>[D] Linear strength-loss rate below the 12% floor (0.02 pts/h per pct demand).</summary>
    public static readonly PctPerHour StrengthLightSlopePctPerHour = PctPerHour.PerHour(0.02);
    /// <summary>[D] Strength-loss rate at the 12% floor (0.24 pts/h), ensuring continuity.</summary>
    public static readonly PctPerHour StrengthYieldFloorPctPerHour =
        PctPerHour.PerHour(StrengthLightSlopePctPerHour.PerHour() * StrengthFloorPct.Percent());
    /// <summary>[D] Accrual premium coefficient: 1 + 2.5 * (demand/100)^2.</summary>
    public static readonly Fraction StrengthPremiumScale = Fraction.Of(2.5);
    /// <summary>[D] Multiplier on discrete near-maximal efforts (Skurvydas 2016).</summary>
    public static readonly Fraction StrengthDiscreteMultiplier = Fraction.Of(2.2);
    /// <summary>[D] Force-demand threshold for discrete near-maximal efforts (85%).</summary>
    public static readonly DemandPct StrengthDiscreteDemandPct = DemandPct.Pct(85.0);
    /// <summary>[D] Slow-pool share interpolated between light demand (0.91 at
    /// 20%, Blacker 2010) and maximal demand (0.50 at 100%, Khassetarash 2022).</summary>
    public static readonly SlowShareFraction StrengthSlowShareAtLightDemand = SlowShareFraction.Fraction(0.91);
    public static readonly SlowShareFraction StrengthSlowShareAtMaxDemand = SlowShareFraction.Fraction(0.50);
    /// <summary>[D] Neuromuscular strength recovery time constants: fast 9 min,
    /// mid 45 min, slow 42 h.</summary>
    public static readonly WorldSeconds StrengthFastTauSec = WorldSeconds.Seconds(540.0);
    public static readonly WorldSeconds StrengthMidTauSec = WorldSeconds.Seconds(2700.0);
    public static readonly WorldSeconds StrengthSlowTauSec = WorldSeconds.Seconds(151200.0);

    /// <summary>[D] Ambient food fraction below which ambient glycogen refuel is zero.</summary>
    public static readonly FoodFraction FuelMinFraction = FoodFraction.Fraction(0.05);

    // --- working-muscle glycogen store
    /// <summary>[D] Working-muscle glycogen store capacity: 200 g = 800 kcal
    /// (Solem, Clauss &amp; Jensen 2025, Front Physiol 16:1620943, PMC12399638).</summary>
    public static readonly MassG GlycogenStoreMassG = MassG.G(200.0);

    /// <summary>[V] Atwater energy density for carbohydrate and protein:
    /// 4.0 kcal/g (FAO Food and Nutrition Paper 77, 2003).</summary>
    public static readonly Fraction CarbKcalPerG = Fraction.Of(4.0);

    /// <summary>[V/D] Carbohydrate share of aerobic oxidation vs relative
    /// intensity (van Loon et al. 2001, J Physiol 536:295-304, PMID 11579177;
    /// Romijn et al. 1993, PMID 8214047).</summary>
    public static readonly IReadOnlyList<(Fraction IntensityFrac, Fraction ShareFrac)> CrossoverFrac =
        Array.AsReadOnly(new (Fraction, Fraction)[]
        {
            (Fraction.Of(0.25), Fraction.Of(0.34)),
            (Fraction.Of(0.45), Fraction.Of(0.46)),
            (Fraction.Of(0.60), Fraction.Of(0.52)),
            (Fraction.Of(0.75), Fraction.Of(0.76)),
            (Fraction.Of(1.00), Fraction.Of(1.00)),
        });

    /// <summary>[V/D] Working-muscle glycogen share of oxidized carbohydrate vs
    /// relative intensity (van Loon et al. 2001, Table 2).</summary>
    public static readonly IReadOnlyList<(Fraction IntensityFrac, Fraction ShareFrac)> MuscleShareFrac =
        Array.AsReadOnly(new (Fraction, Fraction)[]
        {
            (Fraction.Of(0.25), Fraction.Of(0.65)),
            (Fraction.Of(0.45), Fraction.Of(0.76)),
            (Fraction.Of(0.60), Fraction.Of(0.74)),
            (Fraction.Of(0.75), Fraction.Of(0.76)),
            (Fraction.Of(1.00), Fraction.Of(0.80)),
        });

    /// <summary>[D] Sustained ambient-fed awake glycogen resynthesis rate: 2.5 %/h.</summary>
    public static readonly PctPerHour AwakeGlycogenPctPerHour = PctPerHour.PerHour(2.5);
    /// <summary>[D] Active real-food awake carbohydrate glycogen resynthesis rate: 5.5 %/h
    /// (Ivy et al. 1988, PMID 3145274; Blom et al. 1987, PMID 3316904).</summary>
    public static readonly PctPerHour AwakeFedGlycogenSynthPctPerHour = PctPerHour.PerHour(5.5);
    /// <summary>[D] Sleep glycogen resynthesis rate: 7.0 %/h.</summary>
    public static readonly PctPerHour SleepGlycogenPctPerHour = PctPerHour.PerHour(7.0);
    /// <summary>[D] Muscle glycogen ceiling achievable via dietary protein-to-glucose
    /// conversion on zero-carbohydrate diets (75%; Bisschop 2000 / Volek 2016).</summary>
    public static readonly GlycogenPct ZeroCarbProteinGlycogenCeilingPct = GlycogenPct.Pct(75.0);
    /// <summary>[D] Refuel span from 20% floor to 75% zero-carb protein ceiling (55 pts).</summary>
    internal static readonly PctPoints ZeroCarbProteinGlycogenSpanPct =
        PctPoints.Points(ZeroCarbProteinGlycogenCeilingPct.Percent() - OutOfFuelFloorPct.Percent());
    /// <summary>[D] Initial muscle glycogen resynthesis rate at the 20% floor
    /// from dietary protein-to-glucose conversion: 1.5 %/h.</summary>
    public static readonly PctPerHour ZeroCarbProteinGlycogenRatePctPerHour = PctPerHour.PerHour(1.5);
    /// <summary>[D] Slow fasted Cori/gluconeogenic muscle glycogen ceiling (35%;
    /// Casey et al. 2000, PMID 10644538).</summary>
    public static readonly GlycogenPct FastedCoriCeilingPct = GlycogenPct.Pct(35.0);
    /// <summary>[D] Initial fasted Cori recovery rate at the 20% floor: 0.7 %/h.</summary>
    public static readonly PctPerHour FastedCoriRatePctPerHour = PctPerHour.PerHour(0.7);
    /// <summary>First-order fasted Cori exponential decay constant per hour
    /// (0.7 / (35 - 20) ≈ 0.0467 /h).</summary>
    internal static readonly Fraction FastedCoriDecayPerHour =
        FastedCoriRatePctPerHour.PerHour()
        / (FastedCoriCeilingPct.Percent() - OutOfFuelFloorPct.Percent());

    // --- downhill muscle damage
    /// <summary>[D] Downhill muscle-damage healing time constant (32 h; ~95%
    /// healed at 4 days; Bontemps et al. 2020, PMID 32607965).</summary>
    public static readonly WorldHours MuscleDamageTauHours = WorldHours.Hours(32.0);
    /// <summary>[D] Downhill braking muscle-damage accrual coefficient (0.45;
    /// Girard et al. 2018, Pokora et al. 2014).</summary>
    public static readonly Fraction DownhillDamageRateCoeff = Fraction.Of(0.45);
    /// <summary>[D] Whole-day walking leg strength loss floor (1.4 pts/h;
    /// Blacker 2013, Grenier 2012).</summary>
    public static readonly PctPerHour DayStrengthLossPctPerHour = PctPerHour.PerHour(1.4);

    // --- intensity, critical power, and circadian rhythm
    /// <summary>[V] Critical-power loss at full glycogen depletion: 0.15
    /// (Clark 2019 / Norte 2026).</summary>
    public static readonly Fraction CriticalPowerGlycogenLossFrac = Fraction.Of(0.15);
    /// <summary>[D] Circadian performance amplitude: +/-5%.</summary>
    public static readonly Fraction CircadianAmplitudeFrac = Fraction.Of(0.05);
    /// <summary>[D] Circadian performance peak hour: 17:00 (Douglas et al. 2020).</summary>
    public static readonly HourOfDay CircadianPeakHour = HourOfDay.Hours(17.0);
    /// <summary>[D] Downhill muscle-damage running-economy penalty slope: 0.13
    /// (Assumpção et al. 2013, PMC3575608).</summary>
    public static readonly Fraction MuscleDamageRunCostSlopeFrac = Fraction.Of(0.13);
    /// <summary>[V] Maximum running-economy impairment from downhill muscle
    /// damage: +7% (Assumpção et al. 2013).</summary>
    public static readonly Fraction MuscleDamageRunCostMaxFrac = Fraction.Of(0.07);
    /// <summary>[D] Jump cost to the legs' anaerobic reserve: 5%.</summary>
    public static readonly ReserveTankPct JumpDrainPct = ReserveTankPct.Pct(5.0);

    /// <summary>[D] Static terrain surface multipliers and speed caps (m/s),
    /// case-insensitive, rebased to grass = 1.00 (Soule &amp; Goldman 1972,
    /// Lejeune 1998, Pandolf 1976, Kowalsky 2021, Whitmore 2016, Koo 2023).</summary>
    public static readonly IReadOnlyDictionary<string, (TerrainMultiplier TerrainMultiplier, SpeedMps MaxSpeedMps)>
        Surfaces = new ReadOnlyDictionary<string, (TerrainMultiplier TerrainMultiplier, SpeedMps MaxSpeedMps)>(
            new Dictionary<string, (TerrainMultiplier TerrainMultiplier, SpeedMps MaxSpeedMps)>(StringComparer.OrdinalIgnoreCase)
            {
                // Default fallback for unknown surface names.
                ["road"] = (TerrainMultiplier.Factor(1.00), SpeedMps.Mps(6.0)),
                ["grass"] = (TerrainMultiplier.Factor(1.00), SpeedMps.Mps(5.6)),
                ["dirt"] = (TerrainMultiplier.Factor(1.00), SpeedMps.Mps(5.6)),
                ["rock"] = (TerrainMultiplier.Factor(1.10), SpeedMps.Mps(5.8)),
                ["stone"] = (TerrainMultiplier.Factor(1.10), SpeedMps.Mps(5.8)),
                ["gravel"] = (TerrainMultiplier.Factor(1.06), SpeedMps.Mps(5.4)),
                ["forest"] = (TerrainMultiplier.Factor(1.22), SpeedMps.Mps(4.5)),
                ["snow"] = (TerrainMultiplier.Factor(2.50), SpeedMps.Mps(5.3)),
                ["ice"] = (TerrainMultiplier.Factor(1.20), SpeedMps.Mps(5.8)),
                ["sand"] = (TerrainMultiplier.Factor(1.91), SpeedMps.Mps(5.2)),
                ["mud"] = (TerrainMultiplier.Factor(1.64), SpeedMps.Mps(4.8)),
            });
}
