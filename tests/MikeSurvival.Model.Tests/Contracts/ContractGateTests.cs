using System.Reflection;
using System.Runtime.CompilerServices;

namespace MikeSurvival.Model.Tests;

/// <summary>Assembly reflection and source-file gates enforcing strict typed-unit
/// composition across <c>MikeSurvival.Model</c> and <c>MikeSurvival.Units</c>:
/// no model member, compiler-generated helper/closure/state machine, or IL local
/// variable declares a bare <see cref="double"/> or <see cref="float"/>,
/// unit raw values remain internal, and boundary escapes stay confined to their
/// single authorized sites.</summary>
public class ContractGateTests
{
    /// <summary>Raw-number boundary escapes explicitly permitted outside
    /// <see cref="UnitAttribute"/> factory and <c>Value</c> internals.</summary>
    private static readonly HashSet<string> AllowedRawDoubleMembers = new()
    {
        "Fraction.ToDisplayDouble",
    };

    [Fact]
    public void NoModelMemberDeclaresABareDouble()
    {
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            bool isUnitsAssembly = type.Assembly == typeof(Meter).Assembly;
            if (isUnitsAssembly)
            {
                if (type.IsDefined(typeof(CompilerGeneratedAttribute))
                    || type.Name.StartsWith('<'))
                    continue;
                if (type.Name == "UnitMath")
                {
                    Assert.False(type.IsPublic, "UnitMath must remain internal to MikeSurvival.Units.");
                    continue;
                }
            }
            else if (type.Name == "<Module>")
            {
                continue;
            }
            bool isUnit = type.IsDefined(typeof(UnitAttribute));
            bool isBaseUnit = type.IsDefined(typeof(BaseUnitAttribute));
            if (!isUnitsAssembly && (isUnit || isBaseUnit))
            {
                failures.Add($"{type.FullName} applies [Unit] or [BaseUnit] outside MikeSurvival.Units.");
            }
            foreach (MemberInfo member in ScannedMembers(type))
            {
                string key = $"{type.Name}.{member.Name}";
                if (AllowedRawDoubleMembers.Contains(key)) continue;
                if (isUnitsAssembly && isUnit && UnitRawEntryAllows(type, member)) continue;
                foreach (Type declared in DeclaredTypes(member))
                {
                    if (ContainsFloatOrDouble(declared))
                    {
                        failures.Add($"{type.FullName}.{member.Name} declares " +
                            $"{declared.Name} — a bare float/double outside the type " +
                            "system's own raw entries.");
                    }
                }
                if (!isUnitsAssembly && member is MethodBase methodBase
                    && !methodBase.Attributes.HasFlag(MethodAttributes.PinvokeImpl))
                {
                    MethodBody? body = methodBase.GetMethodBody();
                    if (body is not null)
                    {
                        foreach (LocalVariableInfo local in body.LocalVariables)
                        {
                            if (ContainsFloatOrDouble(local.LocalType))
                            {
                                failures.Add($"{type.FullName}.{member.Name} declares IL local " +
                                    $"#{local.LocalIndex} of type {local.LocalType.Name} — a bare " +
                                    "float/double outside the type system's own raw entries.");
                            }
                        }
                    }
                }
            }
        }
        Assert.True(failures.Count == 0,
            "Bare floats or doubles in the model's or unit system's members or locals:\n"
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
    public void InternalModelStateTypesAreNotPublic()
    {
        Assert.True(typeof(MuscleGroup).IsNotPublic);
        Assert.True(typeof(GlycogenStore).IsNotPublic);
        Assert.True(typeof(BodyState).IsNotPublic);
        Assert.True(typeof(WorldState).IsNotPublic);
        Assert.True(typeof(TerrainWorldState).IsNotPublic);
    }

    [Fact]
    public void TheModelIsNotAFriendOfTheUnits()
    {
        var friends = typeof(Meter).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(friend => friend.AssemblyName.Split(',')[0])
            .ToList();
        Assert.DoesNotContain("MikeSurvival.Model", friends);
    }

    [Fact]
    public void UnitTypesCarryTheMarker()
    {
        const BindingFlags ValueFlags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var failures = new List<string>();
        foreach (Type type in GatedTypes())
        {
            if (type.IsDefined(typeof(CompilerGeneratedAttribute))
                || type.Name.StartsWith('<'))
                continue;
            bool isUnitsAssembly = type.Assembly == typeof(Meter).Assembly;
            bool marked = type.IsDefined(typeof(UnitAttribute));
            bool isBaseUnit = type.IsDefined(typeof(BaseUnitAttribute));
            if (!isUnitsAssembly && (marked || isBaseUnit))
                failures.Add($"{type.FullName} applies [Unit] or [BaseUnit] outside MikeSurvival.Units.");
            if (isBaseUnit && !marked)
                failures.Add($"{type.FullName} is a base unit without [Unit].");
            PropertyInfo? value = type.GetProperty("Value", ValueFlags);
            if (value is { PropertyType: not null } && value.PropertyType == typeof(double)
                && !marked)
                failures.Add($"{type.FullName} exposes a raw double Value property without [Unit].");
            if (marked && !type.IsValueType)
                failures.Add($"{type.FullName} is marked [Unit] but is not a value " +
                    "type; unit quantities are readonly structs.");
            if (marked && !type.IsDefined(typeof(IsReadOnlyAttribute), inherit: false))
                failures.Add($"{type.FullName} is marked [Unit] but is not a readonly struct.");
        }
        Assert.True(failures.Count == 0,
            "Unit-marker contract broken:\n" + string.Join("\n", failures));
    }

    [Fact]
    public void ModelPhysicsFilesDoNotCallToDisplayDouble()
    {
        var failures = new List<string>();
        foreach (var (relPath, fullPath) in EnumerateModelSourceFiles())
        {
            string source = File.ReadAllText(fullPath);
            if (source.Contains("ToDisplayDouble", StringComparison.Ordinal))
                failures.Add($"{relPath} calls ToDisplayDouble inside model physics code.");
        }

        Assert.True(failures.Count == 0,
            "Model files must compose strictly through MikeSurvival.Units without ToDisplayDouble:\n"
            + string.Join("\n", failures));
    }

    [Fact]
    public void ToSerializedNumberAppearsOnlyInSaveCodec()
    {
        var failures = new List<string>();
        bool sawSaveCodec = false;
        foreach (var (relPath, fullPath) in EnumerateModelSourceFiles())
        {
            bool isSaveCodec = string.Equals(relPath, "Persistence/SaveCodec.cs", StringComparison.OrdinalIgnoreCase);
            if (isSaveCodec)
                sawSaveCodec = true;

            string source = File.ReadAllText(fullPath);
            if (source.Contains("ToSerializedNumber", StringComparison.Ordinal) && !isSaveCodec)
                failures.Add($"{relPath} references ToSerializedNumber outside Persistence/SaveCodec.cs.");
        }

        Assert.True(sawSaveCodec, "Expected Persistence/SaveCodec.cs in src/MikeSurvival.Model.");
        Assert.True(failures.Count == 0,
            "ToSerializedNumber is restricted to SaveCodec.cs:\n" + string.Join("\n", failures));
    }

    private static IEnumerable<(string RelPath, string FullPath)> EnumerateModelSourceFiles()
    {
        string repoRoot = TestRepoPaths.FindRepoRoot();
        string modelDir = Path.Combine(repoRoot, "src", "MikeSurvival.Model");
        Assert.True(Directory.Exists(modelDir), $"Expected model directory at {modelDir}");

        foreach (string path in Directory.EnumerateFiles(modelDir, "*.cs", SearchOption.AllDirectories))
        {
            string relPath = Path.GetRelativePath(modelDir, path).Replace('\\', '/');
            if (relPath.StartsWith("obj/", StringComparison.OrdinalIgnoreCase)
                || relPath.StartsWith("bin/", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return (relPath, path);
        }
    }

    private static IEnumerable<Type> GatedTypes()
    {
        foreach (Type type in typeof(Energy).Assembly.GetTypes())
            yield return type;
        foreach (Type type in typeof(Meter).Assembly.GetTypes())
            yield return type;
    }

    /// <summary>In <c>MikeSurvival.Model</c>, scans all declared fields (including
    /// compiler-generated backing, closure, and state-machine fields), properties,
    /// methods (including private/protected helpers, accessors, user-defined <c>op_*</c>
    /// operators, local functions, and lambdas), constructors, and events. In
    /// <c>MikeSurvival.Units</c>, scans accessible members plus user-defined <c>op_*</c>
    /// operators.</summary>
    private static IEnumerable<MemberInfo> ScannedMembers(Type type)
    {
        const BindingFlags Scan = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.DeclaredOnly;
        bool isModelAssembly = type.Assembly == typeof(Energy).Assembly;

        foreach (FieldInfo field in type.GetFields(Scan))
        {
            if (!isModelAssembly && field.Name.StartsWith('<'))
                continue;
            if (isModelAssembly || (!field.IsPrivate && !field.IsFamily))
                yield return field;
        }

        foreach (PropertyInfo property in type.GetProperties(Scan))
        {
            if (isModelAssembly || IsAccessible(property.GetMethod) || IsAccessible(property.SetMethod))
                yield return property;
        }

        foreach (MethodInfo method in type.GetMethods(Scan))
        {
            if (isModelAssembly)
            {
                yield return method;
            }
            else
            {
                if (method.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false))
                    continue;
                if (IsAccessorSpecialName(method))
                    continue;

                bool isOperator = method.IsSpecialName && method.Name.StartsWith("op_", StringComparison.Ordinal);
                if (!method.IsPrivate && !method.IsFamily && (!method.IsSpecialName || isOperator))
                    yield return method;
            }
        }

        foreach (ConstructorInfo ctor in type.GetConstructors(Scan))
        {
            if (isModelAssembly || ctor.IsPublic || ctor.IsAssembly || ctor.IsFamilyOrAssembly)
                yield return ctor;
        }

        foreach (EventInfo ev in type.GetEvents(Scan))
        {
            if (isModelAssembly || IsAccessible(ev.AddMethod) || IsAccessible(ev.RemoveMethod))
                yield return ev;
        }
    }

    private static bool IsAccessible(MethodInfo? accessor)
        => accessor is not null && (accessor.IsPublic || accessor.IsAssembly || accessor.IsFamilyOrAssembly);

    private static bool IsAccessorSpecialName(MethodInfo method)
        => method.IsSpecialName
            && (method.Name.StartsWith("get_", StringComparison.Ordinal)
                || method.Name.StartsWith("set_", StringComparison.Ordinal)
                || method.Name.StartsWith("add_", StringComparison.Ordinal)
                || method.Name.StartsWith("remove_", StringComparison.Ordinal));

    /// <summary>The quantity types' own raw entries: the internal <c>Value</c>
    /// readout and static factories returning the unit type itself.</summary>
    private static bool UnitRawEntryAllows(Type type, MemberInfo member)
    {
        if (member is PropertyInfo property)
            return property.Name == "Value";
        if (member is MethodInfo method && method.IsStatic && method.ReturnType == type)
            return true;
        return false;
    }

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
            case EventInfo ev when ev.EventHandlerType is not null:
                yield return ev.EventHandlerType;
                break;
        }
    }

    private static bool ContainsFloatOrDouble(Type type)
    {
        if (type == typeof(double) || type == typeof(float)) return true;
        if (type.IsByRef || type.IsArray || type.IsPointer) return ContainsFloatOrDouble(type.GetElementType()!);
        if (type.IsGenericType)
            return type.GetGenericArguments().Any(ContainsFloatOrDouble);
        if (type.IsFunctionPointer)
            return ContainsFloatOrDouble(type.GetFunctionPointerReturnType())
                || type.GetFunctionPointerParameterTypes().Any(ContainsFloatOrDouble);
        return false;
    }
}
