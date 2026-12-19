#nullable enable
using System;
using System.Text.Json;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>
/// Godot-typed JSON parsing helpers shared by LiveDevBridge and SnowBenchMode.
/// Kept separate from <see cref="LiveDevBridgeSecurity"/> so the security module stays free of Godot references.
/// </summary>
internal static class BridgeJson
{
    public static bool TryGetDouble(JsonElement root, string name, out double value)
        => LiveDevBridgeSecurity.TryGetDouble(root, name, out value);

    public static bool TryGetFloat(JsonElement root, string name, out float value)
    {
        if (LiveDevBridgeSecurity.TryGetDouble(root, name, out double d))
        {
            value = (float)d;
            return true;
        }
        value = 0.0f;
        return false;
    }

    public static bool TryGetString(JsonElement root, string name, out string value)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString() ?? "";
            return true;
        }
        value = "";
        return false;
    }

    public static string GetString(JsonElement root, string name, string fallback)
        => TryGetString(root, name, out string value) ? value : fallback;

    public static bool TryGetInt(JsonElement root, string name, out int value)
    {
        value = 0;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt32(out int iv))
            {
                value = iv;
                return true;
            }
            if (el.TryGetDouble(out double dv) && double.IsFinite(dv))
            {
                value = (int)Math.Clamp(Math.Round(dv), int.MinValue, int.MaxValue);
                return true;
            }
        }
        return false;
    }

    public static int GetInt(JsonElement root, string name, int fallback)
    {
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(name, out JsonElement el)
            && el.ValueKind == JsonValueKind.Number)
        {
            if (TryGetInt(root, name, out int value))
                return value;
            throw new ArgumentException($"Field '{name}' must be a finite integer.");
        }
        return fallback;
    }

    public static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty(name, out JsonElement el)
            && (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False))
        {
            value = el.GetBoolean();
            return true;
        }
        return false;
    }

    public static bool TryGetColor(JsonElement root, string name, out Color color)
    {
        color = Colors.White;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(name, out JsonElement el)
            || el.ValueKind != JsonValueKind.Array)
            return false;
        int len = el.GetArrayLength();
        if (len < 3)
            return false;
        Span<float> c = stackalloc float[4];
        c[3] = 1.0f;
        int count = Math.Min(len, 4);
        for (int i = 0; i < count; i++)
        {
            if (el[i].ValueKind != JsonValueKind.Number || !el[i].TryGetDouble(out double v) || !double.IsFinite(v))
                return false;
            c[i] = (float)v;
        }
        color = new Color(c[0], c[1], c[2], c[3]);
        return true;
    }

    public static bool TryGetVec3(JsonElement root, string name, out Vector3 vec)
    {
        vec = Vector3.One;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(name, out JsonElement el)
            || el.ValueKind != JsonValueKind.Array
            || el.GetArrayLength() < 3)
            return false;
        Span<float> v = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            if (el[i].ValueKind != JsonValueKind.Number || !el[i].TryGetDouble(out double d) || !double.IsFinite(d))
                return false;
            v[i] = (float)d;
        }
        vec = new Vector3(v[0], v[1], v[2]);
        return true;
    }

    public static Variant JsonToVariant(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (!el.TryGetDouble(out double d) || !double.IsFinite(d))
                throw new ArgumentException("Numeric value must be finite.");
            return (float)d;
        }
        if (el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False)
            return el.GetBoolean();
        if (el.ValueKind == JsonValueKind.Array)
        {
            int len = el.GetArrayLength();
            if (len is 2 or 3 or 4)
            {
                Span<float> vals = stackalloc float[4];
                for (int i = 0; i < len; i++)
                {
                    if (el[i].ValueKind != JsonValueKind.Number || !el[i].TryGetDouble(out double dv) || !double.IsFinite(dv))
                        throw new ArgumentException("Vector/Color array elements must be finite numbers.");
                    vals[i] = (float)dv;
                }
                if (len == 2) return new Vector2(vals[0], vals[1]);
                if (len == 3) return new Vector3(vals[0], vals[1], vals[2]);
                return new Color(vals[0], vals[1], vals[2], vals[3]);
            }
            throw new ArgumentException("Vector/Color array must have 2, 3, or 4 numeric elements.");
        }
        if (el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? "";
        throw new ArgumentException($"Unsupported JSON value kind '{el.ValueKind}' for shader parameter.");
    }

    public static void ApplyFloat(JsonElement root, string key, Action<float> setter)
    {
        if (TryGetFloat(root, key, out float value))
            setter(value);
    }

    public static void ApplyDouble(JsonElement root, string key, Action<double> setter)
    {
        if (TryGetDouble(root, key, out double value))
            setter(value);
    }

    public static void ApplyInt(JsonElement root, string key, Action<int> setter)
    {
        if (TryGetInt(root, key, out int value))
            setter(value);
    }

    public static void ApplyBool(JsonElement root, string key, Action<bool> setter)
    {
        if (TryGetBool(root, key, out bool value))
            setter(value);
    }
}
