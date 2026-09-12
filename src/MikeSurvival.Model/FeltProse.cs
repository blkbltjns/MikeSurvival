namespace MikeSurvival.Model;

/// <summary>The part a felt line speaks for: the noun phrase and its verb
/// agreement, and the part's own word where the shared tables' word names
/// the legs. The component thresholds are the design and are shared; the
/// part wordings live here, in the phrase bank.</summary>
public sealed record FeltPart(string Noun, string SoreNoun, string SoftVerb,
    string HardVerb, string Strong, string Heavy, string Lead, string Empty,
    string LeadWeave, string EmptyWeave)
{
    public static readonly FeltPart Legs = new(
        Noun: "legs", SoreNoun: "the legs", SoftVerb: "feel", HardVerb: "are",
        Strong: "strong", Heavy: "heavy",
        Lead: "legs like lead", Empty: "empty — nothing left in them",
        LeadWeave: "legs like lead", EmptyWeave: "and there's nothing left in them");

    public static readonly FeltPart Grip = new(
        Noun: "the grip", SoreNoun: "the grip", SoftVerb: "feels", HardVerb: "is",
        Strong: "strong", Heavy: "heavy",
        Lead: "the grip is like lead", Empty: "empty — nothing left in it",
        LeadWeave: "the grip like lead", EmptyWeave: "and there's nothing left in it");

    public static readonly FeltPart Back = new(
        Noun: "the back", SoreNoun: "the back", SoftVerb: "feels", HardVerb: "is",
        Strong: "strong", Heavy: "heavy",
        Lead: "the back is like lead", Empty: "empty — nothing left in it",
        LeadWeave: "the back like lead", EmptyWeave: "and there's nothing left in it");
}

/// <summary>What a morning row knows that the body's own state cannot say:
/// whether there is a yesterday at all (a first morning has none, and no
/// slot may name one), whether yesterday held a descent (the soreness the
/// legs wake with), how many marches are already in the legs, and whether
/// the body woke fed. The state's own seed picks among the bank's
/// variants.</summary>
public sealed record MorningContext(bool HasYesterday, bool DescentSoreness,
    int MarchesCompleted, bool Fed);

/// <summary>The felt prose: the composition that renders a group's
/// <see cref="FeltAnswer"/> as the hiker's own words, and the phrase bank
/// for the special voices — the morning rows, the tank-out shuffles, and
/// the wrecked composite.
///
/// The composition's rules: the worst component leads; complaints phrase
/// soft when mild ("legs feel heavy") and hard when severe ("legs are
/// empty — nothing left in them"); every component gets its word,
/// positives included — the complete report of a body with nothing to
/// complain of reads "legs feel fresh and strong", the wind's top band as
/// "fresh", the muscle's as "strong"; and soreness under its first
/// threshold is the only silence in the vocabularies. Within a band the
/// bank holds variant phrasings — plain rewordings of the same word — and
/// the seed picks among them, so consecutive rows in one band do not read
/// generated.
///
/// The bank's phrasings are UI copy, not model constants — rendering
/// choices [D], plain and lived-in by design. Selection is deterministic:
/// the seed is the felt state's own numbers (the percents and watts the
/// components read), folded per row — the same state always speaks the
/// same words, and no two rows share a seed unless they share a state. No
/// language model, no wall clock.</summary>
public static class FeltProse
{
    // --- the composition: the regular felt line for one group

    /// <summary>The composed felt line for one group's answer, in the
    /// part's own words. The worst component leads; the rest follow in the
    /// vocabulary's own order (wind, muscle, sore) among equals; clauses
    /// join as a diary line joins, with semicolons. The seed picks the
    /// bank's variant per band, so the same band on consecutive rows draws
    /// different phrasings.</summary>
    public static string Line(FeltAnswer Felt, FeltPart Part, int Seed)
    {
        // The wrecked composite: soreness at its worst band composes the
        // whole line as one sentence instead of joined clauses.
        if (Felt.Sore.Word is not null
            && Felt.Sore.Band == MuscleGroup.SoreBands.Length - 1)
            return Wrecked(Felt, Part, Seed);

        bool WindSpeaks = Felt.Wind.Word is not null;
        bool MuscleSpeaks = Felt.Muscle.Band > 0;
        bool SoreSpeaks = Felt.Sore.Word is not null;
        if (!WindSpeaks && !MuscleSpeaks && !SoreSpeaks)
            return Part == FeltPart.Legs
                ? Pick(Seed, AllClearVariants)
                : $"{Part.Noun} {Part.SoftVerb} fresh and {Part.Strong}";

        var Clauses = new System.Collections.Generic
            .List<(int Band, int Order, string Clause)>();
        if (WindSpeaks)
            Clauses.Add((Felt.Wind.Band, 0,
                WindClause(Felt.Wind.Band, Part, Seed)));
        if (MuscleSpeaks)
            Clauses.Add((Felt.Muscle.Band, 1,
                MuscleClause(Felt.Muscle.Band, Part, Seed)));
        if (SoreSpeaks)
            Clauses.Add((Felt.Sore.Band, 2,
                SoreClause(Felt.Sore.Band, Part, Seed)));
        Clauses.Sort((a, b) =>
        {
            int ByBand = b.Band.CompareTo(a.Band);
            return ByBand != 0 ? ByBand : a.Order.CompareTo(b.Order);
        });
        return string.Join("; ", Clauses.ConvertAll(c => c.Clause));
    }

    /// <summary>The wind component's clause: the legs' voice draws its
    /// variant from the bank, the part lines speak the word verbatim.</summary>
    private static string WindClause(int Band, FeltPart Part, int Seed)
        => Part == FeltPart.Legs
            ? Pick(Seed, WindVariants(Band))
            : MuscleGroup.WindBands[Band].Word!;

    /// <summary>The muscle component's clause: soft-framed while mild, the
    /// word standing alone at its lead band, hard-framed when severe — the
    /// legs' voice drawing its variant from the bank, the part lines their
    /// own part's fixed clause.</summary>
    private static string MuscleClause(int Band, FeltPart Part, int Seed)
    {
        if (Part != FeltPart.Legs) return Band switch
        {
            1 => $"{Part.Noun} {Part.SoftVerb} {Part.Heavy}",
            2 => Part.Lead,
            _ => $"{Part.Noun} {Part.HardVerb} {Part.Empty}",
        };
        return Pick(Seed, MuscleVariants(Band));
    }

    /// <summary>The sore component's clause: the ache named where it sits,
    /// the worse band speaking bare — the legs' voice drawing its variant
    /// from the bank.</summary>
    private static string SoreClause(int Band, FeltPart Part, int Seed)
    {
        if (Part != FeltPart.Legs)
            return Band == 1
                ? $"a dull ache in {Part.SoreNoun}"
                : "sore — aching with every step";
        return Pick(Seed, Band == 1
            ? new[] { "a dull ache in the legs", "a dull ache sitting in the legs" }
            : new[] { "sore — aching with every step", "sore, and every step aches" });
    }

    // --- the legs' phrase bank: within-band variants, each a plain
    // rewording of the band's own word, variant 0 the canonical form

    private static string[] AllClearVariants { get; } =
    {
        "legs feel fresh and strong",
        "the legs feel fresh and strong",
        "legs feel good — fresh and strong",
        "legs feel fresh, strong, ready",
    };

    private static string[] WindVariants(int Band) => Band switch
    {
        1 => new[] { "breathing hard", "the breath running hard" },
        2 => new[]
        {
            "gasping — can't get enough air",
            "gasping, and the air won't come",
        },
        3 => new[]
        {
            "gassed — nothing left in the lungs",
            "gassed — the lungs won't fill",
        },
        _ => new[]
        {
            "empty — every breath burns",
            "every breath scraping — the lungs empty",
        },
    };

    private static string[] MuscleVariants(int Band) => Band switch
    {
        1 => new[]
        {
            "legs feel heavy",
            "the legs are heavy",
            "legs heavy under me",
            "legs feeling their day",
        },
        2 => new[]
        {
            "legs like lead",
            "the legs drag like lead",
            "lead all through the legs",
        },
        _ => new[]
        {
            "legs are empty — nothing left in them",
            "the legs are empty — nothing left",
            "nothing left in the legs at all",
        },
    };

    // --- the phrase bank: the special voices

    /// <summary>The tank-out shuffles: the legs' line when the body is
    /// bonked — the out-of-fuel now-state in feeling's words. Two voices,
    /// with and without the exhaustion flag's "finished" on top; the
    /// state's own percents pick the variant.</summary>
    public static string ShuffleLine(bool Exhausted, int Seed)
    {
        string[] Lines = Exhausted
            ? new[]
              {
                  "finished — the legs empty, shuffling on will alone",
                  "empty and done — shuffling",
              }
            : new[]
              {
                  "the legs have gone hollow — shuffling",
                  "run down to nothing — shuffling",
                  "nothing in the legs but the shuffle",
              };
        return Lines[Pick(Seed, Lines.Length)];
    }

    /// <summary>The morning row's waking prose, composed from the wake
    /// state and what yesterday did to the legs: the descent's soreness,
    /// the marches already in them, or the fresh-and-fed all-clear. One
    /// thought per morning — the worst slot speaks — and nothing trails:
    /// the wake is rest, the wind's channel is silent, and the morning
    /// says what the day's first rows will not repeat. The slots guard
    /// Day 1: no yesterday, no descent and no marches to name. The seed is
    /// the wake state's own percents, so the same morning always wakes to
    /// the same words.</summary>
    public static string MorningLine(FeltAnswer Felt, MorningContext Context,
        int Seed)
    {
        if (Felt.Sore.Word is not null)
        {
            string[] Bank = Context.HasYesterday && Context.DescentSoreness
                ? DescentSoreBank(Felt.Sore.Band)
                : SoreWakeBank(Felt.Sore.Band);
            string SoreLine = Bank[Pick(Seed, Bank.Length)];
            if (Felt.Muscle.Band > 0)
                SoreLine += $"; {MuscleWord(Felt.Muscle.Band)}";
            return SoreLine;
        }
        if (Context.HasYesterday && Context.MarchesCompleted > 0)
        {
            string[] Bank = MarchMorningBank(Context.MarchesCompleted,
                Felt.Muscle.Band);
            return Bank[Pick(Seed, Bank.Length)];
        }
        if (Felt.Muscle.Band == 0)
            return Context.Fed
                ? Pick(Seed,
                    "woke fresh and fed — legs feel fresh and strong",
                    "morning found the legs fresh and strong, breakfast on")
                : Pick(Seed,
                    "woke fresh — legs feel fresh and strong",
                    "morning found the legs fresh and strong");
        // Nothing special to say about the morning: the plain line serves,
        // the same words the day's rows will carry.
        return Line(Felt, FeltPart.Legs, Seed);
    }

    /// <summary>Waking sore after a descent: yesterday's braking did this.</summary>
    private static string[] DescentSoreBank(int Band) => Band switch
    {
        1 => new[]
        {
            "the legs woke with a dull ache from yesterday's descent",
            "yesterday's descent left a dull ache in the legs overnight",
        },
        2 => new[]
        {
            "the legs woke sore from yesterday's descent — " +
            "aching with every step",
            "yesterday's descent caught up overnight; the legs are " +
            "sore — aching with every step",
        },
        _ => new[]
        {
            "the legs woke wrecked — everything aches",
            "wrecked — everything aches this morning; yesterday's " +
            "descent did it",
        },
    };

    /// <summary>Waking sore with no descent to name it.</summary>
    private static string[] SoreWakeBank(int Band) => Band switch
    {
        1 => new[]
        {
            "the legs woke with a dull ache",
            "a dull ache in the legs this morning",
        },
        2 => new[]
        {
            "the legs woke sore — aching with every step",
            "sore — aching with every step this morning",
        },
        _ => new[]
        {
            "the legs woke wrecked — everything aches",
            "wrecked — everything aches this morning",
        },
    };

    /// <summary>The marches already in the legs, by count and by how the
    /// muscle band woke.</summary>
    private static string[] MarchMorningBank(int MarchesCompleted, int Band)
    {
        string Word = MuscleWord(Band);
        return MarchesCompleted switch
        {
            1 => new[]
            {
                $"one march in, and the legs woke {Word}",
                $"the first march is in the legs — they woke {Word}",
            },
            2 => new[]
            {
                $"two marches in, and the legs woke {Word}",
                $"two marches behind them, the legs woke {Word}",
            },
            _ => new[]
            {
                $"{MarchesCompleted} marches in, and the legs woke {Word}",
                $"{MarchesCompleted} marches behind them, the legs woke {Word}",
            },
        };
    }

    /// <summary>The muscle band's word as the morning slots speak it — the
    /// same thresholds as the table, worded to sit in the bank's sentences.</summary>
    private static string MuscleWord(int Band) => Band switch
    {
        0 => "strong",
        1 => "heavy",
        2 => "like lead",
        _ => "empty — nothing left in them",
    };

    /// <summary>The wrecked composite: soreness at its worst band weaves
    /// the whole line into one sentence — the ache leading, the muscle and
    /// the breath woven in behind it. The state's own percents pick the
    /// variant.</summary>
    private static string Wrecked(FeltAnswer Felt, FeltPart Part, int Seed)
    {
        string Weave = Felt.Muscle.Band switch
        {
            0 => Pick(Seed,
                $"though {Part.SoreNoun} still {Part.SoftVerb} {Part.Strong}",
                $"and {Part.SoreNoun} {Part.HardVerb} {Part.Strong} under it somehow"),
            1 => Pick(Seed,
                $"and {Part.SoreNoun} {Part.HardVerb} {Part.Heavy} with it",
                $"{Part.SoreNoun} {Part.HardVerb} {Part.Heavy} the whole way"),
            2 => Pick(Seed,
                Part.LeadWeave,
                $"{Part.LeadWeave} on top of it"),
            _ => Pick(Seed,
                Part.EmptyWeave,
                $"{Part.SoreNoun} emptied out besides"),
        };
        string Wind = Felt.Wind.Word is null ? "" : $", {Felt.Wind.Word}";
        return $"wrecked — everything aches, {Weave}{Wind}";
    }

    /// <summary>The deterministic pick: the seed folded to a bank index.
    /// The same seed always picks the same words.</summary>
    private static int Pick(int Seed, int Count)
        => ((Seed % Count) + Count) % Count;

    private static string Pick(int Seed, string A, string B)
        => Pick(Seed, 2) == 0 ? A : B;

    private static string Pick(int Seed, string[] Variants)
        => Variants[((Seed % Variants.Length) + Variants.Length) % Variants.Length];

    /// <summary>The seed the state-read voices use: the felt state's own
    /// numbers — the supra-line drain, the tank, the strength, the damage —
    /// folded by FNV-1a over their round-trip-exact text — stable across
    /// processes and runtimes, unlike HashCode, so a given state always
    /// speaks the same variant, and consecutive rows in one band, whose
    /// numbers moved, draw different phrases.</summary>
    public static int SeedOf(PowerW WindInput, ReservePct TankInput,
        StrengthPct MuscleInput, EimdPct SoreInput)
        => Seed(WindInput.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "\u001f"
            + TankInput.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "\u001f"
            + MuscleInput.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            + "\u001f"
            + SoreInput.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture));

    private static int Seed(string Words)
    {
        int Hash = unchecked((int)2166136261);
        foreach (char C in Words) Hash = unchecked((Hash ^ C) * 16777619);
        return Hash;
    }
}