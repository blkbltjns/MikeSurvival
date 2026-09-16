using System.Globalization;
using System.Text.RegularExpressions;

namespace MikeSurvival.BodyBench;

/// <summary>The command parser: one line of text in, one typed command out,
/// or the plain-words error. Shared by the REPL and the script runner, so
/// what you type by hand and what a script holds parse identically. Errors
/// speak plainly, never stack traces.</summary>
public static class CommandParser
{
    /// <summary>The verbs, for help and for close-command suggestions.</summary>
    public static readonly string[] Verbs =
    {
        "stand", "walk", "march", "pace", "pack", "carry", "grade", "up",
        "down", "terrain", "ladder", "fight", "jump", "sleep", "wake", "fed",
        "starve", "clock", "ff", "step", "play", "stop", "tick", "set",
        "reset", "note", "state", "could", "watch", "log", "export", "snap",
        "load", "snaps", "fork", "sessions", "use", "drop", "compare", "a-b",
        "run", "save", "help", "hist", "again", "quit",
    };

    /// <summary>The terrain names, in the model's surface index.</summary>
    public static readonly string[] Terrains =
    {
        "road", "grass", "dirt", "rock", "stone", "gravel", "forest",
        "snow", "ice", "sand", "mud",
    };

    /// <summary>Parses one line. Null line (blank) means nothing to do;
    /// Error holds the plain-words lines when the parse refused.</summary>
    public static (SimCommand? Command, List<string>? Error) Parse(
        string? Line)
    {
        if (Line is null) return (null, null);
        string Trimmed = Line.Trim();
        if (Trimmed.Length == 0 || Trimmed.StartsWith("#")) return (null, null);

        string[] Parts = Trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string Verb = Parts[0].ToLowerInvariant();
        string[] Rest = Parts[1..];
        string RestText = Parts.Length > 1
            ? Trimmed[(Parts[0].Length + 1)..] : "";

        switch (Verb)
        {
            case "stand":
                return NoArgs(Rest, Verb) is { } E1 ? Err(E1)
                    : (new SimCommand.Stand(), null);

            case "walk":
            case "march":
            case "pace":
            {
                if (Rest.Length != 1) return Err(MissingSpeed(Verb));
                if (!TryKmh(Rest[0], out double Kmh, out string SpeedError))
                    return Err(SpeedError);
                return (Verb switch
                {
                    "walk" => (SimCommand)new SimCommand.Walk(Kmh),
                    "march" => new SimCommand.March(Kmh),
                    _ => new SimCommand.Pace(Kmh),
                }, null);
            }

            case "pack":
            {
                if (Rest.Length != 1) return Err(One(Verb, "a load in kg"));
                if (!TryNumber(Rest[0], out double Kg, out _))
                    return Err(NotANumber(Rest[0], "a load in kg", "pack 16"));
                if (Kg < 0.0)
                    return Err("A pack is 0 or more kg — nothing changed.");
                return (new SimCommand.Pack(Kg), null);
            }

            case "carry":
            case "ladder":
            case "fight":
            {
                if (Rest.Length != 1 || (Rest[0] != "on" && Rest[0] != "off"))
                    return Err(List(
                        $"\"{Verb}\" takes on or off — like \"{Verb} on\"."));
                bool On = Rest[0] == "on";
                return (Verb switch
                {
                    "carry" => (SimCommand)new SimCommand.Carry(On),
                    "ladder" => new SimCommand.Ladder(On),
                    _ => new SimCommand.Fight(On),
                }, null);
            }

            case "grade":
            {
                if (Rest.Length != 1)
                    return Err(One(Verb, "a grade in percent, like grade 8"));
                if (!TryNumber(Rest[0], out double Pct, out _))
                    return Err(NotANumber(Rest[0], "a grade in percent",
                        "grade 8"));
                return (new SimCommand.Grade(Pct), null);
            }

            case "up":
            case "down":
            {
                if (Rest.Length != 1)
                    return Err(One(Verb, "a grade in percent, like up 8"));
                if (!TryNumber(Rest[0], out double Pct, out _))
                    return Err(NotANumber(Rest[0], "a grade in percent",
                        "up 8"));
                return (new SimCommand.Grade(
                    Verb == "up" ? Math.Abs(Pct) : -Math.Abs(Pct)), null);
            }

            case "terrain":
                if (Rest.Length == 1 && Rest[0] == "list")
                    return (new SimCommand.Terrain("list"), null);
                if (Rest.Length != 1)
                    return Err(One(Verb, "a surface name, like terrain road"));
                if (!Terrains.Contains(Rest[0]))
                    return Err(List(
                        $"No terrain called \"{Rest[0]}\".",
                        $"Terrains: {string.Join(", ", Terrains)}."));
                return (new SimCommand.Terrain(Rest[0]), null);

            case "jump":
                return NoArgs(Rest, Verb) is { } E2 ? Err(E2)
                    : (new SimCommand.Jump(), null);

            case "sleep":
            {
                if (Rest.Length == 0)
                    return (new SimCommand.Sleep(
                        new SleepSpec.ForHours(8.0)), null);
                if (Rest.Length >= 2 && Rest[0] == "until")
                {
                    if (!TryClock(RestText["until ".Length..],
                            out double Hour, out string ClockError))
                        return Err(ClockError);
                    return (new SimCommand.Sleep(
                        new SleepSpec.UntilHour(Hour)), null);
                }
                if (!TryDuration(RestText, out double Hours,
                        out string DurationError))
                    return Err(DurationError);
                if (Hours <= 0.0)
                    return Err(List(
                        "A sleep is some hours — like sleep 8h."));
                return (new SimCommand.Sleep(new SleepSpec.ForHours(Hours)),
                    null);
            }

            case "wake":
                return NoArgs(Rest, Verb) is { } E3 ? Err(E3)
                    : (new SimCommand.Wake(), null);

            case "fed":
            case "starve":
            {
                if (Verb == "starve")
                    return NoArgs(Rest, Verb) is { } E4 ? Err(E4)
                        : (new SimCommand.Fed(false), null);
                if (Rest.Length == 0)
                    return (new SimCommand.Fed(true), null);
                if (Rest.Length == 3 && Rest[1] == "of" && Rest[2] == "demand")
                    Rest = new[] { Rest[0] };
                if (Rest.Length != 1 || !double.TryParse(Rest[0],
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out double FedFrac) || FedFrac is < 0.0 or > 1.0)
                    return Err(One(Verb,
                        "a feeding fraction from 0 to 1, like fed 0.6 of demand — plain fed means fully fed"));
                return (new SimCommand.Fed(true, FedFrac), null);
            }

            case "clock":
            {
                if (Rest.Length != 1)
                    return Err(One(Verb, "an hour, like clock 03:00"));
                if (!TryClock(Rest[0], out double Hour, out string E))
                    return Err(E);
                return (new SimCommand.Clock(Hour), null);
            }

            case "ff":
            case "fastforward":
            {
                if (Rest.Length != 1)
                    return Err(One("ff", "a duration, like ff 2h or ff 30m"));
                if (Rest[0].StartsWith("-", StringComparison.Ordinal)
                    && TryDuration(Rest[0][1..], out _, out _))
                    return Err(List(
                        "Time only moves forward here. To go back, load a " +
                        "snapshot: \"load <name>\"."));
                if (!TryDuration(Rest[0], out double Hours, out string E))
                    return Err(E);
                if (Hours < 0.0)
                    return Err(List(
                        "Time only moves forward here. To go back, load a " +
                        "snapshot: \"load <name>\"."));
                if (Hours == 0.0)
                    return Err(List(
                        "Give a duration above zero — like ff 30m."));
                return (new SimCommand.FastForward(Hours), null);
            }

            case "step":
            {
                int Count = 1;
                if (Rest.Length == 1)
                {
                    if (!int.TryParse(Rest[0], NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out Count)
                        || Count < 1)
                        return Err(List(
                            $"\"{Rest[0]}\" isn't a tick count. A count is a " +
                            "whole number above zero, like step 4."));
                }
                else if (Rest.Length > 1)
                    return Err(One(Verb, "a tick count, like step 4"));
                return (new SimCommand.StepTicks(Count), null);
            }

            case "play":
            {
                double Mult = 1.0;
                if (Rest.Length == 1)
                {
                    if (!TryNumber(Rest[0], out Mult, out _))
                        return Err(NotANumber(Rest[0], "a multiplier",
                            "play 2"));
                    if (Mult <= 0.0)
                        return Err("A play multiplier is above zero — like " +
                            "play 2.");
                }
                else if (Rest.Length > 1)
                    return Err(One(Verb, "a multiplier, like play 2"));
                return (new SimCommand.Play(Mult), null);
            }

            case "stop":
                return NoArgs(Rest, Verb) is { } E5 ? Err(E5)
                    : (new SimCommand.Stop(), null);

            case "tick":
            {
                if (Rest.Length != 1 || (Rest[0] != "1s" && Rest[0] != "1min"))
                    return Err(List(
                        "The tick is 1s or 1min — 1s steps like the diaries, " +
                        "1min like the timeline.",
                        "Like: tick 1min"));
                return (new SimCommand.Tick(Rest[0] == "1s" ? 1 : 60), null);
            }

            case "set":
                return ParseSet(Rest);

            case "reset":
                return NoArgs(Rest, Verb) is { } E6 ? Err(E6)
                    : (new SimCommand.Reset(), null);

            case "note":
                if (RestText.Trim().Length == 0)
                    return Err(List("Note what? Like: note breakfast 700 kcal"));
                return (new SimCommand.Note(RestText), null);

            case "state":
                return NoArgs(Rest, Verb) is { } E7 ? Err(E7)
                    : (new SimCommand.State(), null);

            case "could":
            {
                if (Rest.Length == 1 && Rest[0] == "carry")
                    return (new SimCommand.Could(new CouldQuery.Carry()), null);
                if (Rest.Length == 1 && Rest[0] == "jump")
                    return (new SimCommand.Could(new CouldQuery.Jump()), null);
                if (Rest.Length == 2 && Rest[0] == "march")
                {
                    if (!TryKmh(Rest[1], out double Kmh, out string E))
                        return Err(E);
                    return (new SimCommand.Could(new CouldQuery.MarchAtKmh(Kmh)),
                        null);
                }
                return Err(List(
                    "could asks about the march, the carry, or the jump:",
                    "  could march 6.5    could carry    could jump"));
            }

            case "watch":
            {
                if (Rest.Length == 0)
                    return (new SimCommand.Watch(true, 0.25), null);
                if (Rest.Length == 1 && Rest[0] == "off")
                    return (new SimCommand.Watch(false, 0.25), null);
                if (Rest.Length == 2 && Rest[0] == "every"
                    && TryDuration(Rest[1], out double Hours, out string E)
                    && Hours >= 1.0 / 60.0)
                    return (new SimCommand.Watch(true, Hours), null);
                return Err(List(
                    "watch takes every — like watch every 15m — or off: " +
                    "watch off"));
            }

            case "log":
            {
                if (Rest.Length == 0)
                    return (new SimCommand.Log(null), null);
                if (Rest.Length == 1 && int.TryParse(Rest[0],
                        NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out int Count) && Count > 0)
                    return (new SimCommand.Log(Count), null);
                return Err(List("log takes how many lines — like log 10"));
            }

            case "export":
            {
                if (Rest.Length == 2
                    && (Rest[0] == "timeline" || Rest[0] == "diary"))
                    return (new SimCommand.Export(
                        Rest[0] == "timeline" ? ExportKind.Timeline
                            : ExportKind.Diary, Rest[1]), null);
                return Err(List(
                    "export writes the timeline or the diary table:",
                    "  export timeline <name>    export diary <name>"));
            }

            case "snap":
                if (Rest.Length != 1)
                    return Err(One(Verb, "a name, like snap before-lunch"));
                return (new SimCommand.Snap(Rest[0]), null);

            case "load":
                if (Rest.Length != 1)
                    return Err(One(Verb, "a snapshot name, like load before-lunch"));
                return (new SimCommand.LoadSnap(Rest[0]), null);

            case "snaps":
                return NoArgs(Rest, Verb) is { } E8 ? Err(E8)
                    : (new SimCommand.Snaps(), null);

            case "fork":
                if (Rest.Length == 1)
                    return (new SimCommand.Fork(Rest[0], null), null);
                if (Rest.Length == 3 && Rest[1] == "as")
                    return (new SimCommand.Fork(Rest[0], Rest[2]), null);
                return Err(List(
                    "fork clones a snapshot into a new session:",
                    "  fork <name> [as <session>]"));

            case "sessions":
                return NoArgs(Rest, Verb) is { } E9 ? Err(E9)
                    : (new SimCommand.Sessions(), null);

            case "use":
                if (Rest.Length != 1)
                    return Err(One(Verb, "a session name, like use b"));
                return (new SimCommand.Use(Rest[0]), null);

            case "drop":
                if (Rest.Length != 1)
                    return Err(One(Verb, "a session name, like drop b"));
                return (new SimCommand.Drop(Rest[0]), null);

            case "compare":
                if (Rest.Length != 2)
                    return Err(List(
                        "compare reads two sessions side by side:",
                        "  compare <a> <b>"));
                return (new SimCommand.Compare(Rest[0], Rest[1]), null);

            case "a-b":
            {
                int Vs = Array.IndexOf(Rest, "vs");
                int From = Array.IndexOf(Rest, "from");
                if (Vs > 0 && From == Vs + 2 && Rest.Length == From + 2)
                    return (new SimCommand.AbCompare(Rest[0], Rest[Vs + 1],
                        Rest[From + 1]), null);
                return Err(List(
                    "a-b runs two scripts from one snapshot:",
                    "  a-b <scriptA> vs <scriptB> from <snap>"));
            }

            case "run":
                if (Rest.Length != 1)
                    return Err(One(Verb, "a scenario name or a path, like run march-day"));
                return (new SimCommand.Run(Rest[0]), null);

            case "save":
                if (Rest.Length != 1)
                    return Err(One(Verb, "a script name, like save descent-test"));
                return (new SimCommand.Save(Rest[0]), null);

            case "help":
                if (Rest.Length == 0) return (new SimCommand.Help(null), null);
                if (Rest.Length == 1) return (new SimCommand.Help(Rest[0]), null);
                return Err(List("help takes one verb — like help march"));

            case "hist":
                return NoArgs(Rest, Verb) is { } E10 ? Err(E10)
                    : (new SimCommand.Hist(), null);

            case "again":
                return NoArgs(Rest, Verb) is { } E11 ? Err(E11)
                    : (new SimCommand.Again(), null);

            case "quit":
            case "exit":
                return NoArgs(Rest, Verb) is { } E12 ? Err(E12)
                    : (new SimCommand.Quit(), null);

            default:
                return Err(UnknownCommand(Verb));
        }
    }

    private static (SimCommand? Command, List<string>? Error) ParseSet(
        string[] Rest)
    {
        if (Rest.Length == 2 && Rest[0] == "tanks")
        {
            if (!TryPct(Rest[1], "A tank", out double Pct, out string E))
                return Err(E);
            return (new SimCommand.SetReserve(null, Pct), null);
        }
        if (Rest.Length == 2 && Rest[0] == "glycogen")
        {
            if (!TryPct(Rest[1], "The fuel store", out double Pct,
                    out string E))
                return Err(E);
            return (new SimCommand.SetGlycogen(Pct), null);
        }
        if (Rest.Length == 2 && Rest[0] == "eimd")
        {
            if (!TryPct(Rest[1], "Damage", out double Pct, out string E))
                return Err(E);
            return (new SimCommand.SetEimd(Pct), null);
        }
        if (Rest.Length == 3 && (Rest[0] == "strength"))
        {
            if (!TryGroup(Rest[1], out BenchGroup Group, out string GE))
                return Err(GE);
            if (!TryPct(Rest[2], "Strength", out double Pct, out string E))
                return Err(E);
            return (new SimCommand.SetStrength(Group, Pct), null);
        }
        if (Rest.Length == 2 && TryGroup(Rest[0], out BenchGroup Which,
                out string GroupError))
        {
            if (!TryPct(Rest[1], "A tank", out double Pct, out string E))
                return Err(E);
            return (new SimCommand.SetReserve(Which, Pct), null);
        }
        return Err(List(
            "set writes the state by hand:",
            "  set legs|arms|back <pct>    set tanks <pct>",
            "  set glycogen <pct>    set eimd <pct>    set strength <group> <pct>"));
    }

    private static bool TryGroup(string Text, out BenchGroup Group,
        out string Error)
    {
        switch (Text.ToLowerInvariant())
        {
            case "legs": Group = BenchGroup.Legs; Error = ""; return true;
            case "arms": Group = BenchGroup.Arms; Error = ""; return true;
            case "back": Group = BenchGroup.Back; Error = ""; return true;
            default:
                Group = BenchGroup.Legs;
                Error = List("Groups are legs, arms, and back — like " +
                    "set legs 50.")[0];
                return false;
        }
    }

    /// <summary>A percent 0 to 100, with the plain refusal outside it —
    /// nothing changed.</summary>
    private static bool TryPct(string Text, string What, out double Pct,
        out string Error)
    {
        Pct = 0.0;
        if (!TryNumber(Text, out double Value, out Error))
        {
            Error = NotANumber(Text, "a percent of full", "set glycogen 60");
            return false;
        }
        if (Value > 100.0)
        {
            Error = $"{What} reads 0 to 100. " +
                $"{TextInvariant(Value)} is above full — nothing changed; " +
                "did you mean 100?";
            return false;
        }
        if (Value < 0.0)
        {
            Error = $"{What} reads 0 to 100. " +
                $"{TextInvariant(Value)} is below empty — nothing changed; " +
                "did you mean 0?";
            return false;
        }
        Pct = Value;
        return true;
    }

    private static bool TryKmh(string Text, out double Kmh, out string Error)
    {
        Kmh = 0.0;
        if (!TryNumber(Text, out double Value, out Error))
        {
            Error = $"\"{Text}\" isn't a speed. A speed is a number in " +
                "km/h, like \"walk 6.5\".";
            return false;
        }
        if (Value < 0.0)
        {
            Error = "A pace is 0 or more km/h — nothing changed.";
            return false;
        }
        Kmh = Value;
        return true;
    }

    private static bool TryNumber(string Text, out double Value,
        out string Error)
    {
        Value = 0.0;
        Error = "";
        string Bare = Text
            .Replace("km/h", "").Replace("kg", "").Replace("h", "")
            .Replace("min", "").TrimEnd();
        if (!double.TryParse(Bare, NumberStyles.Float,
                CultureInfo.InvariantCulture, out Value)
            || double.IsNaN(Value) || double.IsInfinity(Value))
        {
            Value = 0.0;
            return false;
        }
        return true;
    }

    /// <summary>The plain not-a-number refusal, worded for what was asked.</summary>
    private static string NotANumber(string Text, string What, string Example)
        => $"\"{Text}\" isn't {What} — like {Example}.";

    /// <summary>A duration: 2h, 30m, 1h30m.</summary>
    public static bool TryDuration(string Text, out double Hours,
        out string Error)
    {
        Hours = 0.0;
        Match M = Regex.Match(Text.Trim(),
            @"^(?<h>\d+(\.\d+)?)h(?<m>\d+(\.\d+)?)m$|^(?<h>\d+(\.\d+)?)h$|^(?<m>\d+(\.\d+)?)m$",
            RegexOptions.CultureInvariant);
        if (!M.Success)
        {
            Error = List(
                $"\"{Text}\" isn't a duration. A duration is like 2h, 30m, " +
                "or 1h30m.")[0];
            return false;
        }
        double H = M.Groups["h"].Success
            ? double.Parse(M.Groups["h"].Value, CultureInfo.InvariantCulture)
            : 0.0;
        double Min = M.Groups["m"].Success
            ? double.Parse(M.Groups["m"].Value, CultureInfo.InvariantCulture)
            : 0.0;
        Hours = H + Min / 60.0;
        Error = "";
        return true;
    }

    /// <summary>A clock time: HH:MM or H:MM.</summary>
    public static bool TryClock(string Text, out double hourOfDay,
        out string Error)
    {
        hourOfDay = 0.0;
        Match M = Regex.Match(Text.Trim(), @"^(?<h>\d{1,2}):(?<m>\d{2})$",
            RegexOptions.CultureInvariant);
        if (!M.Success)
        {
            Error = List(
                $"\"{Text}\" isn't a clock time. A clock time is hour and " +
                "minute, like 03:00.")[0];
            return false;
        }
        int H = int.Parse(M.Groups["h"].Value, CultureInfo.InvariantCulture);
        int Min = int.Parse(M.Groups["m"].Value, CultureInfo.InvariantCulture);
        if (H > 23 || Min > 59)
        {
            Error = List("A clock time runs 00:00 to 23:59.")[0];
            return false;
        }
        hourOfDay = H + Min / 60.0;
        Error = "";
        return true;
    }

    private static string[] MissingSpeed(string Verb)
        => List($"\"{Verb}\" takes a speed in km/h — like {Verb} 6.5.");

    private static string[] One(string Verb, string What)
        => List($"\"{Verb}\" takes {What}.");

    private static string[]? NoArgs(string[] Rest, string Verb)
        => Rest.Length == 0 ? null
            : List($"\"{Verb}\" takes nothing — just \"{Verb}\".");

    private static string[] List(params string[] Lines) => Lines;

    private static (SimCommand? Command, List<string>? Error) Err(
        string[] Lines)
        => (null, Lines.ToList());

    private static (SimCommand? Command, List<string>? Error) Err(string Line)
        => (null, new List<string> { Line });

    private static string TextInvariant(double Value)
        => Value.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>The unknown-command error: what it said, the close commands,
    /// and where the full list lives.</summary>
    public static string[] UnknownCommand(string Word)
    {
        var Close = Verbs
            .Select(Verb => (Verb, Distance: EditDistance(Word, Verb)))
            .Where(P => P.Distance <= 3)
            .OrderBy(P => P.Distance).ThenBy(P => P.Verb)
            .Select(P => P.Verb)
            .Take(6)
            .ToList();
        if (Close.Count > 0)
            return new[]
            {
                $"I don't know \"{Word}\". Close commands: " +
                    $"{string.Join(", ", Close)}.",
                "Type \"help\" for the full list.",
            };
        return new[]
        {
            $"I don't know \"{Word}\".",
            "Type \"help\" for the full list.",
        };
    }

    /// <summary>Levenshtein edit distance, small strings.</summary>
    public static int EditDistance(string A, string B)
    {
        int[,] D = new int[A.Length + 1, B.Length + 1];
        for (int i = 0; i <= A.Length; i++) D[i, 0] = i;
        for (int j = 0; j <= B.Length; j++) D[0, j] = j;
        for (int i = 1; i <= A.Length; i++)
            for (int j = 1; j <= B.Length; j++)
            {
                int Cost = A[i - 1] == B[j - 1] ? 0 : 1;
                D[i, j] = Math.Min(
                    Math.Min(D[i - 1, j] + 1, D[i, j - 1] + 1),
                    D[i - 1, j - 1] + Cost);
            }
        return D[A.Length, B.Length];
    }
}
