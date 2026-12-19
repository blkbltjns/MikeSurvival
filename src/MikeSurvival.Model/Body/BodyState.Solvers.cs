namespace MikeSurvival.Model;

internal sealed partial class BodyState
{
    // --- cross-group watt allocation and pace solvers

    /// <summary>Splits an act's metabolic watts across the three muscle groups by
    /// activity type. The shares always sum back to the whole effort.</summary>
    internal static GroupTriple<PowerW> SplitWattsTriple(PowerW wattsTotal, ActClass actClass)
    {
        var (legsFrac, armsFrac, backFrac) = Energy.AllocationFrac[actClass];
        return new GroupTriple<PowerW>(
            PowerW.W(wattsTotal.W() * legsFrac),
            PowerW.W(wattsTotal.W() * armsFrac),
            PowerW.W(wattsTotal.W() * backFrac));
    }

    /// <summary>Whole-body power at which <paramref name="group"/> reaches
    /// <paramref name="targetWatts"/> under <paramref name="actClassUsed"/>.</summary>
    internal static PowerW WattsAtGroupLimit(GroupKind group, PowerW targetWatts,
        ActClass actClassUsed = ActClass.Locomotion)
    {
        var (legsFrac, armsFrac, backFrac) = Energy.AllocationFrac[actClassUsed];
        Fraction shareFrac = group switch
        {
            GroupKind.Legs => legsFrac,
            GroupKind.Arms => armsFrac,
            _ => backFrac,
        };
        return PowerW.W(targetWatts.W() / shareFrac);
    }

    /// <summary>Smoothly blends metabolic watt allocation from pure Locomotion (85/5/10)
    /// to full HandCarry (55/20/25) across <paramref name="handCarryKg"/> in [0, 5 kg],
    /// eliminating any discontinuous sprint or Back-exhaustion jump at 1 mg.</summary>
    internal static (Fraction LegsFrac, Fraction ArmsFrac, Fraction BackFrac)
        HandCarryAllocationFrac(LoadKg handCarryKg)
    {
        Fraction t = (handCarryKg.Kg() / Fraction.Of(5.0)).Limit01();
        var loc = Energy.AllocationFrac[ActClass.Locomotion];
        var carry = Energy.AllocationFrac[ActClass.HandCarry];
        return (
            loc.Legs + (carry.Legs - loc.Legs) * t,
            loc.Arms + (carry.Arms - loc.Arms) * t,
            loc.Back + (carry.Back - loc.Back) * t);
    }

    internal static GroupTriple<PowerW> SplitWattsTriple(
        PowerW wattsTotal, ActClass actClass, LoadKg handCarryKg)
    {
        if (actClass != ActClass.HandCarry || handCarryKg >= LoadKg.Kg(5.0))
            return SplitWattsTriple(wattsTotal, actClass);
        var (legsFrac, armsFrac, backFrac) = HandCarryAllocationFrac(handCarryKg);
        return new GroupTriple<PowerW>(
            PowerW.W(wattsTotal.W() * legsFrac),
            PowerW.W(wattsTotal.W() * armsFrac),
            PowerW.W(wattsTotal.W() * backFrac));
    }

    internal static PowerW WattsAtGroupLimit(GroupKind group, PowerW targetWatts,
        ActClass actClassUsed, LoadKg handCarryKg)
    {
        if (actClassUsed != ActClass.HandCarry || handCarryKg >= LoadKg.Kg(5.0))
            return WattsAtGroupLimit(group, targetWatts, actClassUsed);
        var (legsFrac, armsFrac, backFrac) = HandCarryAllocationFrac(handCarryKg);
        Fraction shareFrac = group switch
        {
            GroupKind.Legs => legsFrac,
            GroupKind.Arms => armsFrac,
            _ => backFrac,
        };
        return PowerW.W(targetWatts.W() / shareFrac);
    }

    /// <summary>Fastest speed whose metabolic watts stay at or under the group's
    /// sustainable power limit, solved by bisection.</summary>
    internal static SpeedMps SustainablePaceMps(MassKg bodyMassKg, LoadKg loadKg, GradePct gradePct,
        MuscleDamagePct muscleDamagePct, TerrainMultiplier terrainMultiplier, PowerW limitWatts,
        GroupKind group = GroupKind.Legs,
        ActClass actClassUsed = ActClass.Locomotion)
    {
        PowerW wattsAtLimit = WattsAtGroupLimit(group, limitWatts, actClassUsed);
        return PaceForWholeBodyWatts(
            bodyMassKg, loadKg, gradePct, muscleDamagePct, terrainMultiplier, wattsAtLimit);
    }

    internal static SpeedMps SustainablePaceMps(LoadKg loadKg, GradePct gradePct,
        MuscleDamagePct muscleDamagePct, TerrainMultiplier terrainMultiplier, PowerW limitWatts,
        GroupKind group = GroupKind.Legs,
        ActClass actClassUsed = ActClass.Locomotion)
        => SustainablePaceMps(Energy.ReferenceBodyMassKg, loadKg, gradePct, muscleDamagePct,
            terrainMultiplier, limitWatts, group, actClassUsed);

    internal static SpeedMps PaceForWholeBodyWatts(MassKg bodyMassKg, LoadKg loadKg,
        GradePct gradePct, MuscleDamagePct muscleDamagePct, TerrainMultiplier terrainMultiplier,
        PowerW wholeBodyLimitWatts, bool terrainIncludesLoadSinkage = false)
    {
        SpeedMps highMps = SpeedMps.Mps(Fraction.Of(6.0));
        if (Gait.UsedWatts(bodyMassKg, loadKg, highMps, gradePct, muscleDamagePct,
            terrainMultiplier, terrainIncludesLoadSinkage) <= wholeBodyLimitWatts)
            return highMps;
        SpeedMps lowMps = SpeedMps.Zero;
        for (int i = 0; i < 58; i++)
        {
            SpeedMps midMps = SpeedMps.Mps((lowMps.Mps() + highMps.Mps()) / Fraction.Of(2.0));
            if (Gait.UsedWatts(bodyMassKg, loadKg, midMps, gradePct, muscleDamagePct,
                terrainMultiplier, terrainIncludesLoadSinkage) <= wholeBodyLimitWatts)
                lowMps = midMps;
            else
                highMps = midMps;
        }
        return lowMps;
    }

    internal static (TerrainMultiplier TerrainMultiplier, SpeedMps MaxSpeedMps) LookupSurface(string surfaceName)
        => Energy.Surfaces.TryGetValue(surfaceName, out var surface)
            ? surface
            : Energy.Surfaces["road"];

    internal Fraction StrengthPaceScale()
    {
        if (StrengthLevelLegsPct >= Energy.StrengthPaceTaperStartPct)
            return Fraction.One;
        Fraction deficit = (Energy.StrengthPaceTaperStartPct.Percent()
            - StrengthLevelLegsPct.Percent())
            / Energy.StrengthPaceTaperStartPct.Percent();
        return (Fraction.One
            - Fraction.Of(0.55) * deficit.Pow(Fraction.Of(1.4)))
            .LimitTo(Fraction.Of(0.45), Fraction.One);
    }

    /// <summary>Food availability scales glycogen refuel continuously: zero at or
    /// below the starvation floor, rising linearly to full at full availability. [D]</summary>
    internal static RateScaleFraction FuelFactor(FoodFraction foodFraction)
        => foodFraction > Energy.FuelMinFraction
            ? RateScaleFraction.Fraction((foodFraction.Fraction() - Energy.FuelMinFraction.Fraction())
                / (Fraction.One - Energy.FuelMinFraction.Fraction()))
            : RateScaleFraction.Zero;

    /// <summary>Fastest sustainable pace during a one-hand carry: solved against
    /// each bearing group's sustainable power limit minus isometric hand-grip
    /// watts so total effort stays strictly at or below each group's limit.</summary>
    internal SpeedMps CarryPaceCapMps(LoadKg loadKg,
        GradePct gradePct, TerrainMultiplier terrainMultiplier, HourOfDay hourOfDay,
        LoadKg handCarryKg = default, bool terrainIncludesLoadSinkage = false,
        Meter? elevationAslMeters = null)
    {
        LoadKg gripKg = handCarryKg > LoadKg.Zero ? handCarryKg : loadKg;
        PowerW gripW = Gait.HandGripWatts(gripKg);
        PowerW legsWholeW = WattsAtGroupLimit(
            GroupKind.Legs, GroupLimitWattsNow(GroupKind.Legs, hourOfDay, elevationAslMeters),
            ActClass.HandCarry, gripKg) - gripW;
        PowerW armsWholeW = WattsAtGroupLimit(
            GroupKind.Arms, GroupLimitWattsNow(GroupKind.Arms, hourOfDay, elevationAslMeters),
            ActClass.HandCarry, gripKg) - gripW;
        PowerW backWholeW = WattsAtGroupLimit(
            GroupKind.Back, GroupLimitWattsNow(GroupKind.Back, hourOfDay, elevationAslMeters),
            ActClass.HandCarry, gripKg) - gripW;

        PowerW minWholeW = PowerW.Min(legsWholeW, PowerW.Min(armsWholeW, backWholeW));
        return minWholeW > PowerW.Zero
            ? PaceForWholeBodyWatts(BodyMassKg, loadKg, gradePct, MuscleDamagePct,
                terrainMultiplier, minWholeW, terrainIncludesLoadSinkage)
            : SpeedMps.Zero;
    }
}
