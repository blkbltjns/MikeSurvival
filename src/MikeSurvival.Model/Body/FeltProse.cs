using System.Collections.Generic;

namespace MikeSurvival.Model;

/// <summary>The body part a felt line speaks for: noun phrase, verb agreement,
/// and part-specific wording for each muscle band.</summary>
public sealed record FeltPart(string Noun, string SoreNoun, string SoftVerb,
    string HardVerb, string Strong, string Heavy, string LeadClause, string Empty,
    string LeadPhrase, string EmptyClause)
{
    public static readonly FeltPart Legs = new(
        Noun: "legs", SoreNoun: "the legs", SoftVerb: "feel", HardVerb: "are",
        Strong: "strong", Heavy: "heavy",
        LeadClause: "legs like lead", Empty: "spent — nothing left in them",
        LeadPhrase: "legs like lead", EmptyClause: "and there's nothing left in them");

    public static readonly FeltPart Grip = new(
        Noun: "the grip", SoreNoun: "the grip", SoftVerb: "feels", HardVerb: "is",
        Strong: "strong", Heavy: "heavy",
        LeadClause: "the grip is like lead", Empty: "spent — nothing left in it",
        LeadPhrase: "the grip like lead", EmptyClause: "and there's nothing left in it");

    public static readonly FeltPart Back = new(
        Noun: "the back", SoreNoun: "the back", SoftVerb: "feels", HardVerb: "is",
        Strong: "strong", Heavy: "heavy",
        LeadClause: "the back is like lead", Empty: "spent — nothing left in it",
        LeadPhrase: "the back like lead", EmptyClause: "and there's nothing left in it");
}

/// <summary>Morning diary context that the body's live state alone does not
/// record (whether a prior day existed, whether yesterday held a descent,
/// marches completed, and whether waking fed).</summary>
public sealed record MorningContext(bool HasYesterday, bool DescentSoreness,
    int MarchesCompleted, bool Fed);

/// <summary>Deterministic plain-English renderer for <see cref="FeltAnswer"/>.
/// Maps each band combination to one stable canonical phrase with zero
/// per-tick float-hash flickering. Worst severity leads; arms and back lines
/// remain breath-free.</summary>
public static class FeltProse
{
    /// <summary>Renders one group's <see cref="FeltAnswer"/> into a single
    /// deterministic plain-English line. Arms and back always omit breathing
    /// clauses; callers displaying dedicated cardio readouts can pass
    /// <paramref name="includeBreath"/> = <c>false</c> for legs as well.</summary>
    public static string Line(FeltAnswer felt, FeltPart part, bool includeBreath = true)
    {
        bool emitBreath = includeBreath && part == FeltPart.Legs;

        // Worst soreness band composes into a single integrated sentence.
        if (felt.Sore.Word is not null
            && felt.Sore.Band == BodyFeltTables.SoreBands.Length - 1)
            return Wrecked(felt, part, emitBreath);

        bool breathSpeaks = emitBreath && felt.Breath.Word is not null;
        bool muscleSpeaks = felt.Muscle.Band > 0;
        bool soreSpeaks = felt.Sore.Word is not null;
        if (!breathSpeaks && !muscleSpeaks && !soreSpeaks)
            return $"{part.Noun} {part.SoftVerb} fresh and {part.Strong}";

        var clauses = new List<(int Band, int Order, string Clause)>(3);
        if (breathSpeaks)
            clauses.Add((felt.Breath.Band, 0, felt.Breath.Word!));
        if (muscleSpeaks)
            clauses.Add((felt.Muscle.Band, 1, MuscleClause(felt.Muscle, part)));
        if (soreSpeaks)
            clauses.Add((felt.Sore.Band, 2, SoreClause(felt.Sore.Band, part)));

        clauses.Sort((a, b) =>
        {
            int byBand = b.Band.CompareTo(a.Band);
            return byBand != 0 ? byBand : a.Order.CompareTo(b.Order);
        });
        return string.Join("; ", clauses.ConvertAll(c => c.Clause));
    }

    private static string MuscleClause(FeltComponent muscle, FeltPart part)
    {
        if (part == FeltPart.Legs
            && muscle.Source != MuscleFeltSource.Strength
            && muscle.Word is not null)
        {
            return muscle.Word;
        }
        return muscle.Band switch
        {
            1 => $"{part.Noun} {part.SoftVerb} {part.Heavy}",
            2 => part.LeadClause,
            _ => $"{part.Noun} {part.HardVerb} {part.Empty}",
        };
    }

    private static string SoreClause(int band, FeltPart part)
    {
        if (band == 1)
            return $"a dull ache in {part.SoreNoun}";
        return part == FeltPart.Legs
            ? "sore — aching with every step"
            : $"{part.SoreNoun} {part.HardVerb} sore — aching with every effort";
    }

    /// <summary>Canonical out-of-fuel line for legs.</summary>
    public static string OutOfFuelLine(bool exhausted)
        => exhausted
            ? "finished — the legs worn out, dragging on will alone"
            : "the legs have gone hollow — a slow walk";

    /// <summary>Canonical waking line for morning diary entries.</summary>
    public static string MorningLine(FeltAnswer felt, MorningContext context)
    {
        if (felt.Sore.Word is not null)
        {
            string soreLine = context.HasYesterday && context.DescentSoreness
                ? felt.Sore.Band switch
                {
                    1 => "the legs woke with a dull ache from the descent",
                    2 => "the legs woke sore from the descent — aching with every step",
                    _ => "the legs woke wrecked — everything aches",
                }
                : felt.Sore.Band switch
                {
                    1 => "the legs woke with a dull ache",
                    2 => "the legs woke sore — aching with every step",
                    _ => "the legs woke wrecked — everything aches",
                };
            if (felt.Muscle.Band > 0)
            {
                string legClause = felt.Muscle.Source != MuscleFeltSource.Strength && felt.Muscle.Word is not null
                    ? felt.Muscle.Word
                    : $"legs feel {MuscleWord(felt.Muscle.Band)}";
                soreLine += $"; {legClause}";
            }
            return soreLine;
        }

        if (context.HasYesterday && context.MarchesCompleted > 0)
        {
            string word = MuscleWord(felt.Muscle.Band);
            return context.MarchesCompleted switch
            {
                1 => $"one march in, and the legs woke {word}",
                2 => $"two marches in, and the legs woke {word}",
                _ => $"{context.MarchesCompleted} marches in, and the legs woke {word}",
            };
        }

        if (felt.Muscle.Band == 0)
            return context.Fed
                ? "woke fresh and fed — legs feel fresh and strong"
                : "woke fresh — legs feel fresh and strong";

        return Line(felt, FeltPart.Legs, includeBreath: false);
    }

    private static string MuscleWord(int band) => band switch
    {
        0 => "strong",
        1 => "heavy",
        2 => "like lead",
        _ => "spent — nothing left in them",
    };

    private static string Wrecked(FeltAnswer felt, FeltPart part, bool emitBreath)
    {
        string breath = emitBreath && felt.Breath.Word is not null
            ? $", {felt.Breath.Word}"
            : "";

        if (part == FeltPart.Legs
            && felt.Muscle.Source != MuscleFeltSource.Strength
            && felt.Muscle.Word is not null)
        {
            return $"wrecked — everything aches; {felt.Muscle.Word}{breath}";
        }

        string phrase = felt.Muscle.Band switch
        {
            0 => $"though {part.SoreNoun} still {part.SoftVerb} {part.Strong}",
            1 => $"and {part.SoreNoun} {part.HardVerb} {part.Heavy} with it",
            2 => part.LeadPhrase,
            _ => part.EmptyClause,
        };
        return $"wrecked — everything aches, {phrase}{breath}";
    }
}
