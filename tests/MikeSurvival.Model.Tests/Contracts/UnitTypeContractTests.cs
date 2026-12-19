using System.Reflection;

namespace MikeSurvival.Model.Tests;

/// <summary>Mathematical invariants, domain validation, rounding transitivity,
/// and dimensional closure for <c>MikeSurvival.Units</c> value types.</summary>
public class UnitTypeContractTests
{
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

        // At large magnitudes (1e8), adjacent IEEE-754 neighbors must compare distinct on Fraction.
        double largeBase = 1e8;
        long largeBits = BitConverter.DoubleToInt64Bits(largeBase);
        double prevNeighbor = BitConverter.Int64BitsToDouble(largeBits - 1);
        double nextNeighbor = BitConverter.Int64BitsToDouble(largeBits + 1);
        Assert.True(prevNeighbor < largeBase && largeBase < nextNeighbor);
        Assert.True(Fraction.Of(prevNeighbor) < Fraction.Of(largeBase));
        Assert.True(Fraction.Of(largeBase) < Fraction.Of(nextNeighbor));
        Assert.NotEqual(Fraction.Of(prevNeighbor), Fraction.Of(nextNeighbor));

        // Exact raw Min/Max preserve sub-rounding differences rather than silently picking the wrong operand.
        Meter mLow = Meter.Create(1.0);
        Meter mHigh = Meter.Create(1.0 + 1e-8);
        Assert.Equal(1.0, Meter.Min(mHigh, mLow).Meters().ToDisplayDouble());
        Assert.Equal(1.0 + 1e-8, Meter.Max(mLow, mHigh).Meters().ToDisplayDouble());

        // Small scientific ratios must not underflow to zero in comparisons, and -0.0 == +0.0.
        Assert.True(Fraction.Of(1e-12) > Fraction.Zero);
        Assert.True(Fraction.Of(-0.0) == Fraction.Zero);
        Assert.Equal(Fraction.Zero.GetHashCode(), Fraction.Of(-0.0).GetHashCode());
    }

    [Fact]
    public void UnitMathFastPathAndBoundariesPreserveRoundingTransitivityAndHashes()
    {
        // Round(9) structs below 4_500_000.0 match Math.Round(v, 9) and hash identically when equal.
        double[] round9Bases = { 0.0, 1.0, 100.0, 100_000.0, 4_499_999.0 };
        foreach (double b in round9Bases)
        {
            double va = Math.Max(0.0, b - 4e-10);
            double vb = b + 4e-10;
            double ra = Math.Round(va, 9);
            double rb = Math.Round(vb, 9);

            AreaM2 a1 = AreaM2.SquareMeters(va);
            AreaM2 a2 = AreaM2.SquareMeters(vb);
            Assert.Equal(ra == rb, a1 == a2);
            Assert.Equal(ra != rb, a1 != a2);
            Assert.Equal(ra < rb, a1 < a2);
            Assert.Equal(ra <= rb, a1 <= a2);
            Assert.Equal(ra > rb, a1 > a2);
            Assert.Equal(ra >= rb, a1 >= a2);
            if (a1 == a2) Assert.Equal(a1.GetHashCode(), a2.GetHashCode());

            MassKg k1 = MassKg.Kg(va);
            MassKg k2 = MassKg.Kg(vb);
            Assert.Equal(ra == rb, k1 == k2);
            Assert.Equal(ra < rb, k1 < k2);
            if (k1 == k2) Assert.Equal(k1.GetHashCode(), k2.GetHashCode());
        }

        // Below 4_194_304 (where 1 ULP < 5e-10), exercise both distinct-double equal-after-rounding
        // and distinct-after-rounding (+2e-9) paths explicitly.
        double midBase = 100_000.0;
        double midNextUlp = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(midBase) + 1);
        Assert.NotEqual(midBase, midNextUlp);
        Assert.Equal(AreaM2.SquareMeters(midBase), AreaM2.SquareMeters(midNextUlp));
        Assert.Equal(AreaM2.SquareMeters(midBase).GetHashCode(), AreaM2.SquareMeters(midNextUlp).GetHashCode());
        Assert.NotEqual(AreaM2.SquareMeters(midBase), AreaM2.SquareMeters(midBase + 2e-9));
        Assert.True(AreaM2.SquareMeters(midBase) < AreaM2.SquareMeters(midBase + 2e-9));

        // Above 4_500_000.0, Round(9) structs fall back to exact IEEE-754 comparison.
        double hi9A = 4_600_000.0;
        double hi9B = BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(hi9A) + 1);
        Assert.NotEqual(AreaM2.SquareMeters(hi9A), AreaM2.SquareMeters(hi9B));
        Assert.True(AreaM2.SquareMeters(hi9A) < AreaM2.SquareMeters(hi9B));
        Assert.NotEqual(MassKg.Kg(hi9A), MassKg.Kg(hi9B));
        Assert.True(MassKg.Kg(hi9A) < MassKg.Kg(hi9B));
        Assert.NotEqual(
            PressureTendencyKpaPerHour.KpaPerHour(-hi9A),
            PressureTendencyKpaPerHour.KpaPerHour(-hi9B));

        // Negative zero and sub-half-ULP negative values normalize their hash to +0.0.
        Assert.Equal(AreaM2.Zero, AreaM2.SquareMeters(-0.0));
        Assert.Equal(AreaM2.Zero, AreaM2.SquareMeters(-0.000000000001));
        Assert.Equal(AreaM2.Zero.GetHashCode(), AreaM2.SquareMeters(-0.0).GetHashCode());
        Assert.Equal(AreaM2.Zero.GetHashCode(), AreaM2.SquareMeters(-0.000000000001).GetHashCode());
        Assert.Equal(MassKg.Zero.GetHashCode(), MassKg.Kg(-0.0).GetHashCode());
        Assert.Equal(
            PressureTendencyKpaPerHour.Zero,
            PressureTendencyKpaPerHour.KpaPerHour(-0.000000000001));
        Assert.Equal(
            PressureTendencyKpaPerHour.Zero.GetHashCode(),
            PressureTendencyKpaPerHour.KpaPerHour(-0.0).GetHashCode());
        Assert.Equal(
            PressureTendencyKpaPerHour.Zero.GetHashCode(),
            PressureTendencyKpaPerHour.KpaPerHour(-0.000000000001).GetHashCode());

        static double[] BuildBoundaryCluster(double threshold, double delta)
        {
            var list = new List<double>();
            long bits = BitConverter.DoubleToInt64Bits(threshold);
            for (int i = -6; i <= 6; i++)
                list.Add(BitConverter.Int64BitsToDouble(bits + i));
            list.Add(threshold - delta);
            list.Add(threshold + delta);
            list.Sort();
            return list.ToArray();
        }

        // Round(9) transitivity & hash consistency across +-4_500_000.0
        double[] pos9 = BuildBoundaryCluster(4_500_000.0, 1e-9);
        double[] neg9 = BuildBoundaryCluster(-4_500_000.0, 1e-9);
        AssertUnitPreorder(pos9, AreaM2.SquareMeters);
        AssertUnitPreorder(pos9, MassKg.Kg);
        AssertUnitPreorder(pos9, PressureTendencyKpaPerHour.KpaPerHour);
        AssertUnitPreorder(neg9, PressureTendencyKpaPerHour.KpaPerHour);

        // Round(6) transitivity & hash consistency across +-4_500_000_000.0
        double[] pos6 = BuildBoundaryCluster(4_500_000_000.0, 1e-6);
        double[] neg6 = BuildBoundaryCluster(-4_500_000_000.0, 1e-6);
        AssertUnitPreorder(pos6, Meter.Create);
        AssertUnitPreorder(neg6, Meter.Create);
        AssertUnitPreorder(pos6, WorldSeconds.Seconds);
        AssertUnitPreorder(pos6, v => WorldMinutes.Minutes(Fraction.Of(v)));

        Assert.Equal(Meter.Zero, Meter.Create(-0.0));
        Assert.Equal(Meter.Zero, Meter.Create(-1e-7));
        Assert.Equal(Meter.Zero.GetHashCode(), Meter.Create(-0.0).GetHashCode());
        Assert.Equal(Meter.Zero.GetHashCode(), Meter.Create(-1e-7).GetHashCode());
    }

    private static void AssertUnitPreorder<T>(double[] inputs, Func<double, T> create)
        where T : notnull
    {
        static Func<T, T, bool> BindOp(string opName)
        {
            MethodInfo method = typeof(T).GetMethod(
                opName,
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(T), typeof(T) },
                modifiers: null)
                ?? throw new InvalidOperationException($"{typeof(T).Name} does not declare {opName}.");
            return method.CreateDelegate<Func<T, T, bool>>();
        }

        Func<T, T, bool> eq = BindOp("op_Equality");
        Func<T, T, bool> neq = BindOp("op_Inequality");
        Func<T, T, bool> lt = BindOp("op_LessThan");
        Func<T, T, bool> lte = BindOp("op_LessThanOrEqual");
        Func<T, T, bool> gt = BindOp("op_GreaterThan");
        Func<T, T, bool> gte = BindOp("op_GreaterThanOrEqual");

        T[] values = inputs.Select(create).ToArray();
        for (int i = 0; i < values.Length; i++)
        {
            T a = values[i];
            Assert.True(eq(a, a));
            Assert.False(neq(a, a));
            Assert.True(lte(a, a));
            Assert.True(gte(a, a));
            Assert.False(lt(a, a));
            Assert.False(gt(a, a));
            for (int j = 0; j < values.Length; j++)
            {
                T b = values[j];
                Assert.Equal(eq(a, b), eq(b, a));
                Assert.Equal(!eq(a, b), neq(a, b));
                Assert.Equal(lt(a, b), gt(b, a));
                Assert.Equal(lte(a, b), gte(b, a));
                Assert.Equal(lt(a, b) || eq(a, b), lte(a, b));
                Assert.True((lt(a, b) ? 1 : 0) + (eq(a, b) ? 1 : 0) + (gt(a, b) ? 1 : 0) == 1);
                if (eq(a, b))
                    Assert.Equal(a.GetHashCode(), b.GetHashCode());
                for (int k = 0; k < values.Length; k++)
                {
                    T c = values[k];
                    if (lte(a, b) && lte(b, c)) Assert.True(lte(a, c));
                    if (eq(a, b) && eq(b, c)) Assert.True(eq(a, c));
                    if (lt(a, b) && lte(b, c)) Assert.True(lt(a, c));
                    if (lte(a, b) && lt(b, c)) Assert.True(lt(a, c));
                }
            }
        }
    }

    [Fact]
    public void UnitFactoriesRejectNonFiniteAndOutOfDomainValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.G(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.G(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.G(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassG.FromClamped(Fraction.Of(double.PositiveInfinity)));
        Assert.Equal(MassG.Zero, MassG.FromClamped(Fraction.Of(-5.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassRateGPerMin.GPerMin(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassRateGPerMin.GPerMin(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeRateLPerHour.LPerHour(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeRateLPerHour.LPerHour(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SoluteMmol.Mmol(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => SoluteMmol.Mmol(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SoluteMmol.FromClamped(Fraction.Of(double.PositiveInfinity)));
        Assert.Equal(SoluteMmol.Zero, SoluteMmol.FromClamped(Fraction.Of(-3.0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalInsulationClo.Clo(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ThermalInsulationClo.Clo(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.M3PerSec(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ChannelSlope.Ratio(-0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ManningRoughness.Of(-0.04));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.Of(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.From(SpeedMps.Zero, Meter.Create(-0.5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FroudeNumber.From(SpeedMps.Zero, Meter.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fraction.Of(-1.0).Sqrt());
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(-1.0), Meter.Create(0.5), SpeedMps.Mps(Fraction.One)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(1.0), Meter.Create(-0.5), SpeedMps.Mps(Fraction.One)));
        Assert.Throws<ArgumentOutOfRangeException>(() => DischargeM3PerSec.FromContinuity(Meter.Create(1.0), Meter.Create(0.5), SpeedMps.Mps(Fraction.Of(-0.5))));
        Assert.Throws<ArgumentOutOfRangeException>(() => Meter.Create(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => Meter.Create(double.NaN));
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
        Assert.Throws<ArgumentOutOfRangeException>(() => TerrainMultiplier.Factor(0.99));
        Assert.Throws<ArgumentOutOfRangeException>(() => TerrainMultiplier.Factor(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => BreathingRatePerMin.BreathsPerMin(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => BreathingRatePerMin.BreathsPerMin(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => BreathingRatePerMin.BreathsPerMin(double.PositiveInfinity));

        // Watershed history & solid volume units
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.Seconds(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.Seconds(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.Seconds(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldTimeSeconds.FromDays(-10.0) - WorldTimeSeconds.FromDays(-5.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeM3.CubicMeters(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => VolumeM3.CubicMeters(-0.1));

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
        Assert.Throws<ArgumentOutOfRangeException>(() => TempLapseCPerMeter.FromCPerKm(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => TempLapseCPerMeter.FromCPerKm(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => FlashDensityPerKm2PerYear.PerKm2PerYear(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => FlashDensityPerKm2PerYear.PerKm2PerYear(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => FlashDensityPerKm2PerSec.PerKm2PerSec(-1e-12));
        Assert.Throws<ArgumentOutOfRangeException>(() => FlashDensityPerKm2PerSec.PerKm2PerSec(double.NaN));

        // Base & physiology factories reject NaN, Infinity, and negative domain violations
        Assert.Throws<ArgumentOutOfRangeException>(() => MassKg.Kg(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassKg.Kg(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassKg.Kg(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => LoadKg.Kg(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => LoadKg.Kg(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => LoadKg.Kg(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Second.Create(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Second.Create(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => Second.Create(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldHours.Hours(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldHours.Hours(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorldHours.Hours(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PctPerHour.PerHour(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PctPerHour.PerHour(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PctPerHour.PerHour(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConcentrationMmolL.MmolL(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConcentrationMmolL.MmolL(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConcentrationMmolL.MmolL(double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => RateBpm.Bpm(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => RateBpm.Bpm(double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => RateBpm.Bpm(double.NegativeInfinity));

        // Unit(Fraction) and FromFinite(Fraction) reject non-finite inputs
        Fraction posInf = Fraction.Of(double.PositiveInfinity);
        Fraction negInf = Fraction.Of(double.NegativeInfinity);
        Assert.Throws<ArgumentOutOfRangeException>(() => Meter.Meters(posInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => Meter.Meters(negInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassKg.Kg(posInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => MassKg.Kg(negInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpeedMps.Mps(posInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => SpeedMps.Mps(negInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => PowerW.W(posInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => PowerW.W(negInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReserveTankPct.FromFinite(posInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReserveTankPct.FromFinite(negInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => PctPoints.FromFinite(posInf));
        Assert.Throws<ArgumentOutOfRangeException>(() => PctPoints.FromFinite(negInf));

        // HourOfDay normalizes 24:00 to 00:00 and formats invariant clock text cleanly.
        Assert.Equal(HourOfDay.Hours(0.0), HourOfDay.Hours(24.0));
        Assert.Equal("06:30", HourOfDay.Hours(6.5).ToClockText());
        Assert.Equal("00:00", HourOfDay.Hours(24.0).ToClockText());

        // WorldSeconds preserves PositiveInfinity sentinel for open-ended timelines
        WorldSeconds infiniteSpan = WorldSeconds.Seconds(double.PositiveInfinity);
        Assert.False(infiniteSpan.IsFinite());
        Assert.True(infiniteSpan > WorldSeconds.Seconds(1_000_000.0));

        // SubtractClamped clamps cleanly to zero without throwing
        Assert.Equal(VolumeM3.Zero, VolumeM3.CubicMeters(1.0).SubtractClamped(VolumeM3.CubicMeters(2.5)));
        Assert.Equal(VolumeM3.CubicMeters(1.5), VolumeM3.CubicMeters(3.5).SubtractClamped(VolumeM3.CubicMeters(2.0)));
        Assert.Equal(BiomassKgPerM2.Zero, BiomassKgPerM2.KgPerM2(0.5).SubtractClamped(BiomassKgPerM2.KgPerM2(1.25)));
        Assert.Equal(BiomassKgPerM2.KgPerM2(0.75), BiomassKgPerM2.KgPerM2(1.25).SubtractClamped(BiomassKgPerM2.KgPerM2(0.5)));
    }

    [Fact]
    public void WatershedAndEcohydrologyUnitsComposeDimensionally()
    {
        // Signed WorldTimeSeconds preserves negative pre-Day-0 epochs and exact elapsed WorldSeconds
        WorldTimeSeconds geolStart = WorldTimeSeconds.FromYears(-3000.0);
        WorldTimeSeconds oct1 = WorldTimeSeconds.FromDays(-212.0);
        WorldTimeSeconds day0 = WorldTimeSeconds.Zero;
        Assert.True(geolStart < oct1 && oct1 < day0);
        Assert.Equal(WorldSeconds.Seconds(212.0 * 86400.0), day0 - oct1);
        Assert.Equal(day0, oct1 + WorldSeconds.Seconds(212.0 * 86400.0));
        Assert.Equal(oct1, day0 - WorldSeconds.Seconds(212.0 * 86400.0));
        Assert.Equal(-212.0, oct1.Days().ToDisplayDouble(), 9);
        Assert.Equal(-212.0 * 86400.0, WorldTimeSeconds.SignedDelta(oct1, day0).ToDisplayDouble(), 6);

        // VolumeM3 & DischargeM3PerSec conservation closure (L3 = 54 × 54 m = 2,916 m²)
        AreaM2 cellArea = AreaM2.SquareMeters(2916.0);
        Meter waterDepth = Meter.Create(0.25);
        VolumeM3 cellVol = cellArea * waterDepth;
        Assert.Equal(VolumeM3.CubicMeters(729.0), cellVol);
        Assert.Equal(cellVol, waterDepth * cellArea);
        Assert.Equal(waterDepth, cellVol / cellArea);

        WorldSeconds dtHour = WorldSeconds.Seconds(3600.0);
        DischargeM3PerSec q = cellVol / dtHour;
        Assert.Equal(cellVol, q * dtHour);

        // Ecohydrology dimensional closure (AreaM2 / AreaM2 stays Fraction)
        Fraction areaRatio = AreaM2.SquareMeters(8748.0) / cellArea;
        Assert.Equal(3.0, areaRatio.ToDisplayDouble(), 9);
        LeafAreaIndex canopyLai = LeafAreaIndex.FromCanopyArea(AreaM2.SquareMeters(8748.0), cellArea);
        Assert.Equal(LeafAreaIndex.Of(3.0), canopyLai);

        BiomassKgPerM2 grassBio = BiomassKgPerM2.KgPerM2(0.15);
        SpecificLeafAreaM2PerKg grassSla = SpecificLeafAreaM2PerKg.FromRatio(AreaM2.SquareMeters(16.0), MassKg.Kg(1.0));
        Assert.Equal(LeafAreaIndex.Of(2.4), grassBio * grassSla);
        Assert.Equal(MassKg.Kg(437.4), grassBio * cellArea);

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

        // Temperature lapse rate and lightning flash-density units
        TempLapseCPerMeter lapse = TempLapseCPerMeter.FromCPerKm(6.5);
        Assert.Equal(6.5, lapse.CPerKm().ToDisplayDouble(), 9);
        Assert.Equal(TempDeltaC.DeltaC(6.5), lapse * Meter.Create(1000.0));
        FlashDensityPerKm2PerYear annualFlash = FlashDensityPerKm2PerYear.PerKm2PerYear(4.0);
        Assert.Equal(4.0, annualFlash.PerKm2PerYear().ToDisplayDouble(), 9);
        FlashDensityPerKm2PerSec tinyFlash = FlashDensityPerKm2PerSec.PerKm2PerSec(1e-12);
        Assert.True(tinyFlash > FlashDensityPerKm2PerSec.Zero);
    }
}
