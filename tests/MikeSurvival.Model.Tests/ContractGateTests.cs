using System.Reflection;
using MikeSurvival.Model;
using Xunit;

namespace MikeSurvival.Model.Tests;

/// <summary>The contract gate: no public or internal member of the model
/// declares a bare System.Double — no parameter, return, field, or property.
/// The raw numbers of the type system live at its own entries: the base
/// units' Create factories (the whole surface of a [BaseUnit] type), the
/// quantity types' parse factories and internal FromRaw, and the constants
/// surface's derivation members, whose published coefficients have no
/// quantity type and are named below. Everything else in the model's API is
/// a typed quantity.</summary>
public class ContractGateTests
{
    /// <summary>The numbers the model keeps raw: every published or chosen
    /// coefficient that has no quantity type in the model's type set, the
    /// tables those coefficients are read through, and the one interpolation
    /// helper whose parameter is such a table. Each is a figure with a source
    /// tag on the constants surface — ml/kg/min, METs, kcal per gram, an
    /// exponent, a share, a tau, an interpolation anchor. Nothing here is a
    /// formula: a law takes and returns typed quantities and composes through
    /// their operators.</summary>
    private static readonly HashSet<string> ConstantsSurfaceRaw = new()
    {
        "WorldClock.FactorSleepDilation",
        "Energy.Vo2maxMlPerKgMin",
        "Energy.ShuffleFrac",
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
        "Energy.StrengthYieldAtMax",
        "Energy.StrengthYieldExponent",
        "Energy.StrengthLightSlopePctPerHour",
        "Energy.StrengthYieldFloorPctPerHour",
        "Energy.StrengthPremiumScale",
        "Energy.StrengthDiscreteMultiplier",
        "GlycogenStore.Interpolate",
    };

    [Fact]
    public void NoModelMemberDeclaresABareDouble()
    {
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            if (type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute))
                || type.Name.StartsWith("<", StringComparison.Ordinal))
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
        // The raw number is the model's own: a quantity's Value is internal to
        // the assembly, and the only things that cross that line are the
        // type's own factories, its operators, and the named doors a display
        // needs. This pins the sealing so it cannot drift back into a public
        // readout that every consumer can do arithmetic on.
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
        // The capability facade: the groups and the fuel store are the body's
        // machinery, unreachable outside the model assembly — the shell asks
        // Body. The gate pins the visibility so it cannot quietly regress.
        Assert.True(typeof(MuscleGroup).IsNotPublic);
        Assert.True(typeof(GlycogenStore).IsNotPublic);
    }

    [Fact]
    public void TheModelIsNotAFriendOfTheUnits()
    {
        // The seal itself: a unit's raw number is internal to the units
        // assembly, and the model is not a friend of it — the model composes
        // quantities through the types' operators and named doors, and cannot
        // read one. The instrument tier stays a friend because printing a
        // number is its whole job. If this fails, the model has been granted
        // a way back to raw numbers.
        var Friends = typeof(Meter).Assembly
            .GetCustomAttributes<System.Runtime.CompilerServices.InternalsVisibleToAttribute>()
            .Select(Friend => Friend.AssemblyName.Split(',')[0])
            .ToList();
        Assert.DoesNotContain("MikeSurvival.Model", Friends);
    }

    [Fact]
    public void UnitTypesCarryTheMarker()
    {
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            if (type.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute))
                || type.Name.StartsWith("<", StringComparison.Ordinal))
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

    /// <summary>Every type the gate governs: the model's own, and the unit
    /// types' own assembly, which the same contract covers — a quantity's raw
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
            if (!field.IsPrivate && !field.IsFamily && !field.Name.StartsWith("<"))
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
    /// the factories that build the type itself from raw numbers — the parse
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

    /// <summary>Whether the type is double or embeds one — through arrays,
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
