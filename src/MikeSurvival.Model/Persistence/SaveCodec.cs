using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace MikeSurvival.Model;

/// <summary>
/// Serialization codec for model state dictionaries: boxes typed unit figures
/// as serialized numbers and decodes values from native .NET primitives,
/// <see cref="Fraction"/> instances, or boxed <c>System.Text.Json.JsonElement</c>
/// tokens without introducing a direct <c>System.Text.Json</c> dependency.
/// </summary>
internal static class SaveCodec
{
    private const string JsonElementFullName = "System.Text.Json.JsonElement";
    private static volatile JsonAccessor? s_json;

    // SOLE allowed .ToSerializedNumber() call site in MikeSurvival.Model (ContractGateTests).
    internal static object Box(Fraction value) => value.ToSerializedNumber();

    internal static bool HasNonNullKey(Dictionary<string, object>? dict, string key)
        => dict is not null && dict.TryGetValue(key, out object? raw) && !IsNullValue(raw);

    internal static Fraction ReadFractionOrDefault(Dictionary<string, object>? dict, string key, Fraction fallback)
        => TryReadScalar(
            dict,
            key,
            fallback,
            "Fraction",
            isBoolean: false,
            readJsonValue: static (json, raw) => json.GetFraction(raw),
            parseString: static text => Fraction.Of(Convert.ToDouble(text, CultureInfo.InvariantCulture)),
            convertRaw: static raw => Fraction.Of(Convert.ToDouble(raw, CultureInfo.InvariantCulture)));

    internal static int ReadInt32OrDefault(Dictionary<string, object>? dict, string key, int fallback)
        => TryReadScalar(
            dict,
            key,
            fallback,
            "Int32",
            isBoolean: false,
            readJsonValue: static (json, raw) => json.GetInt32(raw),
            parseString: static text => int.Parse(text, CultureInfo.InvariantCulture),
            convertRaw: static raw => Convert.ToInt32(raw, CultureInfo.InvariantCulture));

    internal static ulong ReadUInt64OrDefault(Dictionary<string, object>? dict, string key, ulong fallback)
        => TryReadScalar(
            dict,
            key,
            fallback,
            "UInt64",
            isBoolean: false,
            readJsonValue: static (json, raw) => json.GetUInt64(raw),
            parseString: static text => ulong.Parse(text, CultureInfo.InvariantCulture),
            convertRaw: static raw => Convert.ToUInt64(raw, CultureInfo.InvariantCulture));

    internal static byte ReadByteOrDefault(Dictionary<string, object>? dict, string key, byte fallback)
        => TryReadScalar(
            dict,
            key,
            fallback,
            "Byte",
            isBoolean: false,
            readJsonValue: static (json, raw) => json.GetByte(raw),
            parseString: static text => byte.Parse(text, CultureInfo.InvariantCulture),
            convertRaw: static raw => Convert.ToByte(raw, CultureInfo.InvariantCulture));

    internal static bool ReadBooleanOrDefault(Dictionary<string, object>? dict, string key, bool fallback)
        => TryReadScalar(
            dict,
            key,
            fallback,
            "Boolean",
            isBoolean: true,
            readJsonValue: static (json, raw) => json.GetBoolean(raw),
            parseString: static text => bool.Parse(text),
            convertRaw: static raw => Convert.ToBoolean(raw, CultureInfo.InvariantCulture));

    internal static string ReadStringOrDefault(Dictionary<string, object>? dict, string key, string fallback)
        => ReadNullableString(dict, key) ?? fallback;

    internal static string? ReadNullableString(Dictionary<string, object>? dict, string key)
    {
        if (dict is null || !dict.TryGetValue(key, out object? raw) || raw is null)
            return null;
        if (TryGetJson(raw, out JsonAccessor? json))
        {
            return json!.GetValueKind(raw) switch
            {
                "String" => json.GetString(raw),
                "Null" => null,
                _ => raw.ToString(),
            };
        }
        return raw is string text ? text : Convert.ToString(raw, CultureInfo.InvariantCulture);
    }

    internal static List<Dictionary<string, object>> ReadDictionaryList(Dictionary<string, object>? dict, string key)
    {
        var result = new List<Dictionary<string, object>>();
        if (dict is null || !dict.TryGetValue(key, out object? raw) || raw is null)
            return result;

        if (raw is IEnumerable<Dictionary<string, object>> typedList)
        {
            result.AddRange(typedList);
            return result;
        }

        if (TryGetJson(raw, out JsonAccessor? json))
        {
            if (json!.GetValueKind(raw) == "Array")
            {
                foreach (object? element in json.EnumerateArray(raw))
                {
                    if (element is not null && json.GetValueKind(element) == "Object")
                        result.Add(ReadJsonObject(element, json));
                }
            }
            return result;
        }

        if (raw is IEnumerable sequence && raw is not string)
        {
            foreach (object? item in sequence)
            {
                if (item is Dictionary<string, object> itemDict)
                    result.Add(itemDict);
                else if (item is not null && TryGetJson(item, out JsonAccessor? itemJson) && itemJson!.GetValueKind(item) == "Object")
                    result.Add(ReadJsonObject(item, itemJson));
            }
        }

        return result;
    }

    private static T TryReadScalar<T>(
        Dictionary<string, object>? dict,
        string key,
        T fallback,
        string targetTypeName,
        bool isBoolean,
        Func<JsonAccessor, object, T> readJsonValue,
        Func<string, T> parseString,
        Func<object, T> convertRaw)
    {
        if (dict is null || !dict.TryGetValue(key, out object? raw) || raw is null)
            return fallback;
        if (raw is T typed)
            return typed;
        if (TryGetJson(raw, out JsonAccessor? json))
        {
            string kind = json!.GetValueKind(raw);
            if (kind == "Null")
                return fallback;
            if (isBoolean ? (kind == "True" || kind == "False") : kind == "Number")
                return readJsonValue(json, raw);
            if (kind == "String")
                return parseString(json.GetString(raw) ?? throw new FormatException($"JSON string for {targetTypeName} was null."));
            throw new FormatException($"Unexpected JSON token kind '{kind}' for {targetTypeName}.");
        }
        return convertRaw(raw);
    }

    private static bool IsNullValue(object? raw)
    {
        if (raw is null)
            return true;
        return TryGetJson(raw, out JsonAccessor? json) && json!.GetValueKind(raw) == "Null";
    }

    private static Dictionary<string, object> ReadJsonObject(object jsonObj, JsonAccessor json)
    {
        var dict = new Dictionary<string, object>();
        foreach (object? property in json.EnumerateObject(jsonObj))
        {
            if (property is null)
                continue;
            string? name = json.GetPropName(property);
            object? value = json.GetPropValue(property);
            if (name is not null && value is not null)
                dict[name] = value;
        }
        return dict;
    }

    private static bool TryGetJson(object raw, out JsonAccessor? json)
    {
        Type type = raw.GetType();
        if (!string.Equals(type.FullName, JsonElementFullName, StringComparison.Ordinal))
        {
            json = null;
            return false;
        }

        JsonAccessor? cached = s_json;
        if (cached is null || cached.ElementType != type)
        {
            cached = new JsonAccessor(type);
            s_json = cached;
        }
        json = cached;
        return true;
    }

    private sealed class JsonAccessor
    {
        public readonly Type ElementType;
        public readonly Func<object, string> GetValueKind;
        public readonly Func<object, Fraction> GetFraction;
        public readonly Func<object, int> GetInt32;
        public readonly Func<object, ulong> GetUInt64;
        public readonly Func<object, byte> GetByte;
        public readonly Func<object, bool> GetBoolean;
        public readonly Func<object, string?> GetString;
        public readonly Func<object, IEnumerable> EnumerateArray;
        public readonly Func<object, IEnumerable> EnumerateObject;
        public readonly Func<object, string?> GetPropName;
        public readonly Func<object, object?> GetPropValue;

        public JsonAccessor(Type elementType)
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance;
            ElementType = elementType;

            PropertyInfo valueKindProp = elementType.GetProperty("ValueKind", Flags)
                ?? throw new MissingMemberException(elementType.FullName, "ValueKind");
            MethodInfo getDoubleMethod = elementType.GetMethod("GetDouble", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "GetDouble");
            MethodInfo getInt32Method = elementType.GetMethod("GetInt32", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "GetInt32");
            MethodInfo getUInt64Method = elementType.GetMethod("GetUInt64", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "GetUInt64");
            MethodInfo getByteMethod = elementType.GetMethod("GetByte", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "GetByte");
            MethodInfo getBooleanMethod = elementType.GetMethod("GetBoolean", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "GetBoolean");
            MethodInfo getStringMethod = elementType.GetMethod("GetString", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "GetString");
            MethodInfo enumerateArrayMethod = elementType.GetMethod("EnumerateArray", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "EnumerateArray");
            MethodInfo enumerateObjectMethod = elementType.GetMethod("EnumerateObject", Flags, null, Type.EmptyTypes, null)
                ?? throw new MissingMemberException(elementType.FullName, "EnumerateObject");

            Type propType = enumerateObjectMethod.ReturnType.GetProperty("Current", Flags)?.PropertyType
                ?? throw new MissingMemberException(enumerateObjectMethod.ReturnType.FullName, "Current");
            PropertyInfo propNameProp = propType.GetProperty("Name", Flags)
                ?? throw new MissingMemberException(propType.FullName, "Name");
            PropertyInfo propValueProp = propType.GetProperty("Value", Flags)
                ?? throw new MissingMemberException(propType.FullName, "Value");

            ParameterExpression elemParam = Expression.Parameter(typeof(object), "element");
            UnaryExpression typedElem = Expression.Convert(elemParam, elementType);

            MethodInfo objectToString = typeof(object).GetMethod(nameof(ToString), Type.EmptyTypes)!;
            Expression kindBoxed = Expression.Convert(Expression.Property(typedElem, valueKindProp), typeof(object));
            Expression kindString = Expression.Coalesce(Expression.Call(kindBoxed, objectToString), Expression.Constant(string.Empty));
            GetValueKind = Expression.Lambda<Func<object, string>>(kindString, elemParam).Compile();

            MethodCallExpression rawNumberCall = Expression.Call(typedElem, getDoubleMethod);
            MethodCallExpression fractionOfCall = Expression.Call(typeof(Fraction), nameof(Fraction.Of), Type.EmptyTypes, rawNumberCall);
            GetFraction = Expression.Lambda<Func<object, Fraction>>(fractionOfCall, elemParam).Compile();

            GetInt32 = Expression.Lambda<Func<object, int>>(Expression.Call(typedElem, getInt32Method), elemParam).Compile();
            GetUInt64 = Expression.Lambda<Func<object, ulong>>(Expression.Call(typedElem, getUInt64Method), elemParam).Compile();
            GetByte = Expression.Lambda<Func<object, byte>>(Expression.Call(typedElem, getByteMethod), elemParam).Compile();
            GetBoolean = Expression.Lambda<Func<object, bool>>(Expression.Call(typedElem, getBooleanMethod), elemParam).Compile();
            GetString = Expression.Lambda<Func<object, string?>>(Expression.Call(typedElem, getStringMethod), elemParam).Compile();
            EnumerateArray = Expression.Lambda<Func<object, IEnumerable>>(
                Expression.Convert(Expression.Call(typedElem, enumerateArrayMethod), typeof(IEnumerable)), elemParam).Compile();
            EnumerateObject = Expression.Lambda<Func<object, IEnumerable>>(
                Expression.Convert(Expression.Call(typedElem, enumerateObjectMethod), typeof(IEnumerable)), elemParam).Compile();

            ParameterExpression propParam = Expression.Parameter(typeof(object), "property");
            UnaryExpression typedProp = Expression.Convert(propParam, propType);
            GetPropName = Expression.Lambda<Func<object, string?>>(Expression.Property(typedProp, propNameProp), propParam).Compile();
            GetPropValue = Expression.Lambda<Func<object, object?>>(
                Expression.Convert(Expression.Property(typedProp, propValueProp), typeof(object)), propParam).Compile();
        }
    }
}
