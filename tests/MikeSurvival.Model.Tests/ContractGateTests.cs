using System.Reflection;
using MikeSurvival.Model;
using Xunit;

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
                if (isBaseUnit) continue;
                if (isUnit && UnitRawEntryAllows(type, member)) continue;
                foreach (Type declared in DeclaredTypes(member))
                {
                    if (ContainsDouble(declared))
                    {
                        failures.Add($"{type.FullName}.{member.Name} declares " +
                            $"{declared.Name} — a bare double outside the type " +
                            "system's own raw entries.");
                    }
                }
            }
        }
        Assert.True(failures.Count == 0,
            "Bare doubles in the model's public or internal surface:\n"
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
    public void FractionAndMeterComparisonMatchesRoundingAcrossMagnitudes()
    {
        double[] bases = { 0.0, 1.0, 2.0, 10.0, 1e4, 1e6, 1e8, -1.0, -2.0, -1e4 };
        foreach (double b in bases)
        {
            double fa = b - 5e-10;
            double fb = b + 5e-10;
            double rFa = Math.Round(fa, 9);
            double rFb = Math.Round(fb, 9);
            Fraction f1 = Fraction.Of(fa);
            Fraction f2 = Fraction.Of(fb);
            Assert.Equal(rFa == rFb, f1 == f2);
            Assert.Equal(rFa != rFb, f1 != f2);
            Assert.Equal(rFa < rFb, f1 < f2);
            Assert.Equal(rFa <= rFb, f1 <= f2);
            Assert.Equal(rFa > rFb, f1 > f2);
            Assert.Equal(rFa >= rFb, f1 >= f2);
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

    /// <summary>Whether the type is double or embeds one, through arrays,
    /// generic arguments, or tuple elements.</summary>
    private static bool ContainsDouble(Type type)
    {
        if (type == typeof(double)) return true;
        if (type.IsArray) return ContainsDouble(type.GetElementType()!);
        if (type.IsGenericType)
            return type.GetGenericArguments().Any(ContainsDouble);
        return false;
    }
}
