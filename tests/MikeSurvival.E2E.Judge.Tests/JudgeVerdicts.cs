using System.Text.Json;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>One day's verdict, in the plausibility panel's schema: the day
/// title, the ruling, what seemed implausible, and the judge's own
/// notes.</summary>
public sealed record DayVerdict(
    string Day, bool Plausible, IReadOnlyList<string> ImplausibleElements,
    string Notes)
{
    public override string ToString() =>
        $"{Day}: {(Plausible ? "plausible" : "IMPLAUSIBLE")}";
}

/// <summary>One day's verdict from the naive-reader judge: the day title,
/// whether it rings true as felt human experience, and what read wrong or
/// artificial.</summary>
public sealed record FeelsRealVerdict(
    string Day, bool FeelsReal, IReadOnlyList<string> OffNotes)
{
    public override string ToString() =>
        $"{Day}: {(FeelsReal ? "feels real" : "OFF")}";
}

/// <summary>The naive reader's reply entry, decoded from its JSON.</summary>
internal sealed class FeelsRealVerdictDto
{
    public string Day { get; set; } = "";
    public bool FeelsReal { get; set; }
    public List<string>? OffNotes { get; set; }
}

/// <summary>The JSON the judge's reply is decoded from — the same entry
/// shape the panel files in artifacts/plausibility/verdicts-judge-*.json.
/// Nullable so a judge that omits an empty list still maps.</summary>
internal sealed class DayVerdictDto
{
    public string Day { get; set; } = "";
    public bool Plausible { get; set; }
    public List<string>? ImplausibleElements { get; set; }
    public string? Notes { get; set; }
}

/// <summary>The judge call or its reply broke the protocol: a bad HTTP
/// status, an unparseable reply, or no verdicts in it. An empty reply —
/// reasoning but no content — is marked and gets the one retry that a
/// substantive verdict never gets. Never carries credentials.</summary>
public sealed class JudgeProtocolException(string message,
    bool emptyReply = false) : Exception(message)
{
    /// <summary>True when the reply carried reasoning but no content —
    /// nothing substantive came back and the call may retry.</summary>
    public bool EmptyReply { get; } = emptyReply;
}

/// <summary>Parses the judge's reply into day verdicts. The reply may wrap
/// the JSON in prose or markdown fences; the JSON value is carved out and
/// a bare array or an object holding one is accepted. Anything else is a
/// plain error.</summary>
public static class VerdictParser
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static IReadOnlyList<DayVerdict> Parse(string reply)
    {
        string json = ExtractJson(reply);
        List<DayVerdictDto>? dtos;
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement array = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : FindFirstArrayProperty(doc.RootElement, reply);
            dtos = JsonSerializer.Deserialize<List<DayVerdictDto>>(array, Options);
        }
        catch (JsonException e)
        {
            throw new JudgeProtocolException(
                "Judge reply holds no parseable JSON (" + e.Message +
                "). Reply: " + TruncateForError(reply));
        }
        if (dtos is null || dtos.Count == 0)
            throw new JudgeProtocolException(
                "Judge returned no day verdicts. Reply: " + TruncateForError(reply));
        return dtos.Select(dto => new DayVerdict(
                dto.Day, dto.Plausible,
                dto.ImplausibleElements ?? new List<string>(),
                dto.Notes ?? ""))
            .ToList();
    }

    /// <summary>Parses the naive reader's reply the same way: the JSON
    /// carved out of prose or fences, one {day, feelsReal, offNotes} entry
    /// per day, anything else a plain error.</summary>
    public static IReadOnlyList<FeelsRealVerdict> ParseFeelReal(string reply)
    {
        string json = ExtractJson(reply);
        List<FeelsRealVerdictDto>? dtos;
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement array = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : FindFirstArrayProperty(doc.RootElement, reply);
            dtos = JsonSerializer.Deserialize<List<FeelsRealVerdictDto>>(
                array, Options);
        }
        catch (JsonException e)
        {
            throw new JudgeProtocolException(
                "The naive reader's reply holds no parseable JSON (" + e.Message +
                "). Reply: " + TruncateForError(reply));
        }
        if (dtos is null || dtos.Count == 0)
            throw new JudgeProtocolException(
                "The naive reader returned no day verdicts. Reply: " +
                TruncateForError(reply));
        return dtos.Select(dto => new FeelsRealVerdict(
                dto.Day, dto.FeelsReal,
                dto.OffNotes ?? new List<string>()))
            .ToList();
    }

    /// <summary>Carves the JSON value out of the reply: from the first
    /// bracket to the last matching closer, so prose or markdown fences
    /// around it do not matter.</summary>
    public static string ExtractJson(string reply)
    {
        int first = reply.IndexOfAny(['[', '{']);
        if (first < 0)
            throw new JudgeProtocolException(
                "Judge reply holds no JSON. Reply: " + TruncateForError(reply));
        char open = reply[first];
        char close = open == '[' ? ']' : '}';
        int last = reply.LastIndexOf(close);
        if (last < first)
            throw new JudgeProtocolException(
                $"Judge reply holds no closing '{close}'. Reply: " +
                TruncateForError(reply));
        return reply[first..(last + 1)];
    }

    private static JsonElement FindFirstArrayProperty(JsonElement root, string reply)
    {
        foreach (var property in root.EnumerateObject())
            if (property.Value.ValueKind == JsonValueKind.Array)
                return property.Value;
        throw new JudgeProtocolException(
            "Judge reply holds an object with no verdict array. Reply: " +
            TruncateForError(reply));
    }

    /// <summary>A bounded excerpt for error messages.</summary>
    public static string TruncateForError(string text) => text.Length <= 600
        ? text
        : text[..600] + " …[truncated]";
}
