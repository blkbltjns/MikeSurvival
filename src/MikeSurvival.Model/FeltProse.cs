namespace MikeSurvival.Model;

/// <summary>The part a felt line speaks for: the noun phrase, its verb
/// agreement, and the part's own wording for each shared
/// component word.</summary>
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

/// <summary>What a morning row knows that the body's own state cannot say:
/// whether there is a yesterday at all, whether yesterday held a descent,
/// how many marches are already in the legs, and whether the body woke
/// fed.</summary>
public sealed record MorningContext(bool HasYesterday, bool DescentSoreness,
    int MarchesCompleted, bool Fed);

/// <summary>The felt prose: renders a group's <see cref="FeltAnswer"/> as
/// the hiker's own words, with the phrase banks for the morning rows, the
/// out-of-fuel lines and the wrecked composite. The worst component leads;
/// every component gets its word, positives included; soreness under its
/// first threshold is the only silence. Variant phrasings exist per band
/// and the seed picks among them. Selection is deterministic: the seed is
/// the felt state's own numbers, so the same state always speaks the same
/// words. The bank's phrasings are UI copy, rendering choices [D], not
/// model constants. No language model, no wall clock.</summary>
public static class FeltProse
{
    // --- the composition: the regular felt line for one group

    /// <summary>The composed felt line for one group's answer, in the
    /// part's own words. The worst component leads; the rest follow in the
    /// vocabulary's own order among equals; clauses join with semicolons.
    /// The seed picks the bank's variant per band. Soreness at its worst
    /// band composes the whole line as one sentence instead.</summary>
    public static string Line(FeltAnswer Felt, FeltPart Part, int Seed)
    {
        // Soreness at its worst band composes the whole line as one
        // sentence instead of joined clauses.
        if (Felt.Sore.Word is not null
            && Felt.Sore.Band == MuscleGroup.SoreBands.Length - 1)
            return Wrecked(Felt, Part, Seed);

        bool BreathSpeaks = Felt.Breath.Word is not null;
        bool MuscleSpeaks = Felt.Muscle.Band > 0;
        bool SoreSpeaks = Felt.Sore.Word is not null;
        if (!BreathSpeaks && !MuscleSpeaks && !SoreSpeaks)
            return Part == FeltPart.Legs
                ? Pick(Seed, AllClearVariants)
                : $"{Part.Noun} {Part.SoftVerb} fresh and {Part.Strong}";

        var Clauses = new System.Collections.Generic
            .List<(int Band, int Order, string Clause)>();
        if (BreathSpeaks)
            Clauses.Add((Felt.Breath.Band, 0,
                BreathClause(Felt.Breath.Band, Part, Seed)));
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

    /// <summary>The wind component's clause: the legs draw their variant
    /// from the bank, the other parts speak the word verbatim.</summary>
    private static string BreathClause(int Band, FeltPart Part, int Seed)
        => Part == FeltPart.Legs
            ? Pick(Seed, BreathVariants(Band))
            : MuscleGroup.BreathBands[Band].Word!;

    /// <summary>The muscle component's clause: soft-framed while mild, the
    /// word standing alone at its lead band, hard-framed when severe. The
    /// legs draw their variant from the bank; the other parts use fixed
    /// clauses.</summary>
    private static string MuscleClause(int Band, FeltPart Part, int Seed)
    {
        if (Part != FeltPart.Legs) return Band switch
        {
            1 => $"{Part.Noun} {Part.SoftVerb} {Part.Heavy}",
            2 => Part.LeadClause,
            _ => $"{Part.Noun} {Part.HardVerb} {Part.Empty}",
        };
        return Pick(Seed, MuscleVariants(Band));
    }

    /// <summary>The sore component's clause: the ache named where it sits,
    /// bare at the worse band.</summary>
    private static string SoreClause(int Band, FeltPart Part, int Seed)
    {
        if (Part != FeltPart.Legs)
            return Band == 1
                ? $"a dull ache in {Part.SoreNoun}"
                : "sore — aching with every step";
        return Pick(Seed, Band == 1 ? SoreBand1Variants : SoreBand2Variants);
    }

    // --- the legs' phrase bank: within-band variants, each a plain
    // rewording of the band's own word, variant 0 the canonical form

    private static readonly string[] SoreBand1Variants =
    {
        "a dull ache in the legs",
        "a dull ache sitting in the legs",
    };

    private static readonly string[] SoreBand2Variants =
    {
        "sore — aching with every step",
        "sore, and every step aches",
    };

    private static readonly string[] AllClearVariants =
    {
        "legs feel fresh and strong",
        "the legs feel fresh and strong",
        "legs feel good — fresh and strong",
        "legs feel fresh, strong, ready",
    };

    private static readonly string[] BreathBand1Variants =
    {
        "breathing hard",
        "the breath running hard",
    };

    private static readonly string[] BreathBand2Variants =
    {
        "gasping — can't get enough air",
        "gasping, and the air won't come",
    };

    private static readonly string[] BreathBand3Variants =
    {
        "breathless — can't fill the lungs",
        "breathless — the lungs won't fill",
    };

    private static readonly string[] BreathBand4Variants =
    {
        "starved of air — every breath burns",
        "every breath scraping — no air in the lungs",
    };

    private static readonly string[] MuscleBand1Variants =
    {
        "legs feel heavy",
        "the legs are heavy",
        "legs heavy under me",
        "legs tiring",
    };

    private static readonly string[] MuscleBand2Variants =
    {
        "legs like lead",
        "the legs drag like lead",
        "lead all through the legs",
    };

    private static readonly string[] MuscleBand3Variants =
    {
        "the legs are spent — nothing left in them",
        "the legs are spent — nothing left",
        "nothing left in the legs at all",
    };

    private static readonly string[] OutOfFuelExhaustedVariants =
    {
        "finished — the legs worn out, dragging on will alone",
        "out of fuel and done — a slow walk",
    };

    private static readonly string[] OutOfFuelVariants =
    {
        "the legs have gone hollow — a slow walk",
        "run down to nothing — a slow walk",
        "nothing in the legs but a slow walk",
    };

    private static readonly string[] DescentSoreBand1Variants =
    {
        "the legs woke with a dull ache from the descent",
        "the descent left a dull ache in the legs overnight",
    };

    private static readonly string[] DescentSoreBand2Variants =
    {
        "the legs woke sore from the descent — aching with every step",
        "the descent caught up overnight; the legs are sore — aching with every step",
    };

    private static readonly string[] DescentSoreBand3Variants =
    {
        "the legs woke wrecked — everything aches",
        "wrecked — everything aches this morning; the descent did it",
    };

    private static readonly string[] SoreWakeBand1Variants =
    {
        "the legs woke with a dull ache",
        "a dull ache in the legs this morning",
    };

    private static readonly string[] SoreWakeBand2Variants =
    {
        "the legs woke sore — aching with every step",
        "sore — aching with every step this morning",
    };

    private static readonly string[] SoreWakeBand3Variants =
    {
        "the legs woke wrecked — everything aches",
        "wrecked — everything aches this morning",
    };

    private static string[] BreathVariants(int Band) => Band switch
    {
        1 => BreathBand1Variants,
        2 => BreathBand2Variants,
        3 => BreathBand3Variants,
        _ => BreathBand4Variants,
    };

    private static string[] MuscleVariants(int Band) => Band switch
    {
        1 => MuscleBand1Variants,
        2 => MuscleBand2Variants,
        _ => MuscleBand3Variants,
    };

    // --- the special voices

    /// <summary>The legs' line when the body is out of fuel: two voices,
    /// with and without the exhaustion flag's "finished" on top. The seed
    /// picks the variant.</summary>
    public static string OutOfFuelLine(bool Exhausted, int Seed)
        => Pick(Seed, Exhausted ? OutOfFuelExhaustedVariants : OutOfFuelVariants);

    /// <summary>The morning row's waking line: the group's felt read
    /// composed with what yesterday did — soreness from a descent,
    /// marches already in the legs, or the fresh-and-fed all-clear. A
    /// first morning has no yesterday to name. The seed picks among
    /// synonymous variants, so the same morning always reads the same.</summary>
    public static string MorningLine(FeltAnswer Felt, MorningContext Context,
        int Seed)
    {
        if (Felt.Sore.Word is not null)
        {
            string[] Bank = Context.HasYesterday && Context.DescentSoreness
                ? DescentSoreBank(Felt.Sore.Band)
                : SoreWakeBank(Felt.Sore.Band);
            string SoreLine = Pick(Seed, Bank);
            if (Felt.Muscle.Band > 0)
                SoreLine += $"; {MuscleWord(Felt.Muscle.Band)}";
            return SoreLine;
        }
        if (Context.HasYesterday && Context.MarchesCompleted > 0)
        {
            string[] Bank = MarchMorningBank(Context.MarchesCompleted,
                Felt.Muscle.Band);
            return Pick(Seed, Bank);
        }
        if (Felt.Muscle.Band == 0)
            return Context.Fed
                ? Pick(Seed,
                    "woke fresh and fed — legs feel fresh and strong",
                    "morning found the legs fresh and strong, breakfast on")
                : Pick(Seed,
                    "woke fresh — legs feel fresh and strong",
                    "morning found the legs fresh and strong");
        return Line(Felt, FeltPart.Legs, Seed);
    }

    /// <summary>Waking sore after a descent: yesterday's braking did this.</summary>
    private static string[] DescentSoreBank(int Band) => Band switch
    {
        1 => DescentSoreBand1Variants,
        2 => DescentSoreBand2Variants,
        _ => DescentSoreBand3Variants,
    };

    /// <summary>Waking sore with no descent to name it.</summary>
    private static string[] SoreWakeBank(int Band) => Band switch
    {
        1 => SoreWakeBand1Variants,
        2 => SoreWakeBand2Variants,
        _ => SoreWakeBand3Variants,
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

    /// <summary>The muscle band's word as the morning lines speak it,
    /// worded to sit in the bank's sentences.</summary>
    private static string MuscleWord(int Band) => Band switch
    {
        0 => "strong",
        1 => "heavy",
        2 => "like lead",
        _ => "spent — nothing left in them",
    };

    /// <summary>The wrecked composite: soreness at its worst band weaves
    /// the whole line into one sentence, the ache leading, the muscle and
    /// the breath woven in behind it. The seed picks the variant.</summary>
    private static string Wrecked(FeltAnswer Felt, FeltPart Part, int Seed)
    {
        string phrase = Felt.Muscle.Band switch
        {
            0 => Pick(Seed,
                $"though {Part.SoreNoun} still {Part.SoftVerb} {Part.Strong}",
                $"and {Part.SoreNoun} {Part.HardVerb} {Part.Strong} under it somehow"),
            1 => Pick(Seed,
                $"and {Part.SoreNoun} {Part.HardVerb} {Part.Heavy} with it",
                $"{Part.SoreNoun} {Part.HardVerb} {Part.Heavy} the whole way"),
            2 => Pick(Seed,
                Part.LeadPhrase,
                $"{Part.LeadPhrase} on top of it"),
            _ => Pick(Seed,
                Part.EmptyClause,
                $"{Part.SoreNoun} emptied out besides"),
        };
        string Breath = Felt.Breath.Word is null ? "" : $", {Felt.Breath.Word}";
        return $"wrecked — everything aches, {phrase}{Breath}";
    }

    /// <summary>The deterministic pick: the seed folded to a bank
    /// index.</summary>
    private static int Pick(int Seed, int Count)
        => ((Seed % Count) + Count) % Count;

    private static string Pick(int Seed, string A, string B)
        => Pick(Seed, 2) == 0 ? A : B;

    private static string Pick(int Seed, string[] Variants)
        => Variants[Pick(Seed, Variants.Length)];

    /// <summary>The seed the state-read voices use: the felt state's own
    /// numbers folded by FNV-1a over their round-trip-exact text — stable
    /// across processes and runtimes, unlike HashCode, so a given state
    /// always speaks the same variant.</summary>
    public static int SeedOf(PowerW BreathInput, ReserveTankPct TankInput,
        StrengthPct MuscleInput, EimdPct SoreInput)
        => Seed(BreathInput.W().RoundTripText()
            + "\u001f"
            + TankInput.Percent().RoundTripText()
            + "\u001f"
            + MuscleInput.Percent().RoundTripText()
            + "\u001f"
            + SoreInput.Percent().RoundTripText());

    private static int Seed(string text)
    {
        int Hash = unchecked((int)2166136261);
        foreach (char C in text) Hash = unchecked((Hash ^ C) * 16777619);
        return Hash;
    }
}
