using System.Text.Json;
using MikeSurvival.Model;

namespace MikeSurvival.AgentRun;

/// <summary>The golden route: the terrain writer's output, frozen as the
/// fixture the runs load. JSON on disk, a Route in the world.</summary>
public sealed record GoldenRoute(
    double RouteMiles,
    double RationsKcal,
    string Description,
    IReadOnlyList<GoldenStretch> Stretches)
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
    };

    public Route Build() => new(Stretches.Select(stretch =>
        new Stretch(
            Meter.Meters(Fraction.Of(stretch.Miles * Program.MetersPerMile)),
            GradePct.Pct(stretch.GradePct),
            stretch.SurfaceName)).ToList());

    public string ToJson()
        => JsonSerializer.Serialize(new
        {
            routeMiles = RouteMiles,
            rationsKcal = RationsKcal,
            description = Description,
            stretches = Stretches.Select(stretch => new
            {
                miles = stretch.Miles,
                gradePct = stretch.GradePct,
                surface = stretch.SurfaceName,
                note = stretch.Note,
            }),
        }, IndentedJsonOptions);

    public static GoldenRoute FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        double routeMiles = root.GetProperty("routeMiles").GetDouble();
        double rationsKcal = root.GetProperty("rationsKcal").GetDouble();
        if (!double.IsFinite(routeMiles) || routeMiles <= 0.0)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Golden route must have positive finite routeMiles (got {routeMiles})."));
        if (!double.IsFinite(rationsKcal) || rationsKcal < 0.0)
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Golden route must have non-negative finite rationsKcal (got {rationsKcal})."));

        var stretches = new List<GoldenStretch>();
        foreach (JsonElement element in root.GetProperty("stretches").EnumerateArray())
        {
            double miles = element.GetProperty("miles").GetDouble();
            double gradePct = element.GetProperty("gradePct").GetDouble();
            if (!double.IsFinite(miles) || miles <= 0.0)
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"Golden route stretch must have positive finite miles (got {miles})."));
            if (!double.IsFinite(gradePct))
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"Golden route stretch must have finite gradePct (got {gradePct})."));

            string surface = Program.NormalizeSurfaceName(element.GetProperty("surface").GetString());
            string note = element.TryGetProperty("note", out var noteElement)
                && noteElement.ValueKind == JsonValueKind.String
                ? noteElement.GetString() ?? ""
                : "";
            stretches.Add(new GoldenStretch(miles, gradePct, surface, note));
        }
        if (stretches.Count == 0)
            throw new InvalidOperationException("Golden route must contain at least one stretch.");

        string description = root.TryGetProperty("description", out var descElement)
            && descElement.ValueKind == JsonValueKind.String
            ? descElement.GetString() ?? "unnamed country"
            : "unnamed country";

        return new GoldenRoute(routeMiles, rationsKcal, description, stretches);
    }

    public string Breakdown()
        => string.Join(Environment.NewLine, Stretches.Select((stretch, index) =>
            FormattableString.Invariant(
                $"  {index + 1}. {stretch.Miles:0.00} mi, {stretch.GradePct:+0.#;-0.#;0}% {stretch.SurfaceName} — {stretch.Note}")));
}

/// <summary>One named stretch of the golden route, as the route writer
/// wrote it.</summary>
public sealed record GoldenStretch(
    double Miles,
    double GradePct,
    string SurfaceName,
    string Note);
