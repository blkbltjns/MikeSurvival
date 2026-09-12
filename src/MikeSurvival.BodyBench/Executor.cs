using System.Globalization;
using System.Text;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>What one command produced: the lines to print, whether the parse
/// or the execution refused, whether the bench should quit, and where an
/// export or save landed.</summary>
public sealed class Report
{
    public List<string> Lines = new();
    public bool Error;
    public bool Quit;
    public string? Path;

    public static Report From(IEnumerable<string> Lines, bool Error = false)
        => new() { Lines = Lines.ToList(), Error = Error };
}

/// <summary>The command layer's dispatcher: a typed command in, session
/// mutations and a report out. The executor owns the session registry, the
/// in-memory snapshots, the command history, and the artifact writers. The
/// same executor runs the REPL's keystrokes and a script's lines, so a hand
/// session and a script run are the same numbers.</summary>
public sealed class Executor
{
    /// <summary>Where exports, snapshots, and saved scripts land, relative to
    /// the working directory.</summary>
    public string ArtifactsDir { get; set; } = "artifacts/bench";

    /// <summary>Where curated scripts live.</summary>
    public string ScenariosDir { get; set; } = "scenarios";

    private readonly Dictionary<string, BenchSession> _sessions = new();
    private string _active = "main";
    private readonly Dictionary<string, SortedDictionary<string, string>>
        _snaps = new();
    private readonly List<string> _history = new();
    private string? _lastLine;

    public Executor()
    {
        _sessions[_active] = new BenchSession();
    }

    public BenchSession Session => _sessions[_active];
    public string ActiveName => _active;
    public IReadOnlyDictionary<string, BenchSession> Sessions => _sessions;

    /// <summary>The play hook: the console app paces play against the wall
    /// clock — the engine itself has none. Null (headless) refuses play.</summary>
    public Func<SimCommand.Play, Report>? PlayHandler { get; set; }

    private static readonly string[] MetaVerbs =
    {
        "help", "hist", "again", "state", "can", "log", "snaps", "sessions",
        "compare", "quit", "exit",
    };

    /// <summary>Parses and runs one line. A blank line or a comment does
    /// nothing. The line is recorded in the history, so save can write a
    /// script back.</summary>
    public Report Execute(string? Line)
    {
        if (Line is null) return new Report();
        string Trimmed = Line.Trim();
        if (Trimmed.Length == 0 || Trimmed.StartsWith("#",
                StringComparison.Ordinal))
            return new Report();

        (SimCommand? Command, List<string>? Error) = CommandParser.Parse(
            Trimmed);
        if (Error is not null)
        {
            _history.Add(Trimmed);
            return new Report { Lines = Error, Error = true };
        }
        _history.Add(Trimmed);
        _lastLine = Trimmed;
        return Dispatch(Command!);
    }

    /// <summary>Runs one typed command, for callers that already hold the
    /// parsed command (fork, A/B, tests). Not recorded in the history.</summary>
    public Report ExecuteCommand(SimCommand Command) => Dispatch(Command);

    private Report Dispatch(SimCommand Command) => Command switch
    {
        SimCommand.Stand => CmdStand(),
        SimCommand.Walk W => CmdWalk(W),
        SimCommand.March M => CmdMarch(M),
        SimCommand.Pace P => CmdPace(P),
        SimCommand.Pack Pk => CmdPack(Pk),
        SimCommand.Carry C => CmdCarry(C),
        SimCommand.Grade G => CmdGrade(G),
        SimCommand.Terrain T => CmdTerrain(T),
        SimCommand.Ladder L => CmdFlag(L.On, "ladder",
            L.On ? "on the ladder — climbing at 0.5 m/s." : "off the ladder."),
        SimCommand.Fight F => CmdFlag(F.On, "fight",
            F.On ? "fighting — sustained combat effort." : "standing down."),
        SimCommand.Jump J => CmdJump(J),
        SimCommand.Sleep S => CmdSleep(S),
        SimCommand.Wake => new Report { Lines = { "you're awake." } },
        SimCommand.Fed F => CmdFed(F),
        SimCommand.Clock C => CmdClock(C),
        SimCommand.FastForward F => CmdFastForward(F),
        SimCommand.StepTicks S => CmdStep(S),
        SimCommand.Play P => PlayHandler is { } Handler
            ? Handler(P)
            : new Report
            {
                Lines = { "play needs a console to stop it — use ff <dur> here." },
                Error = true,
            },
        SimCommand.Stop => new Report { Lines = { "not playing." } },
        SimCommand.Tick T => CmdTick(T),
        SimCommand.SetReserve S => CmdSetReserve(S),
        SimCommand.SetGlycogen G => CmdSetGlycogen(G),
        SimCommand.SetEimd E => CmdSetEimd(E),
        SimCommand.SetStrength S => CmdSetStrength(S),
        SimCommand.Reset => CmdReset(),
        SimCommand.Note N => CmdNote(N),
        SimCommand.State => new Report { Lines = { Session.StateDump() } },
        SimCommand.Can C => CmdCan(C),
        SimCommand.Watch W => CmdWatch(W),
        SimCommand.Log L => CmdLog(L),
        SimCommand.Export E => CmdExport(E),
        SimCommand.Snap S => CmdSnap(S),
        SimCommand.LoadSnap L => CmdLoadSnap(L),
        SimCommand.Snaps => CmdSnaps(),
        SimCommand.Fork F => CmdFork(F),
        SimCommand.Sessions => CmdSessions(),
        SimCommand.Use U => CmdUse(U),
        SimCommand.Drop D => CmdDrop(D),
        SimCommand.Compare C => CmdCompare(C),
        SimCommand.Ab A => CmdAb(A),
        SimCommand.Run R => CmdRun(R),
        SimCommand.Save S => CmdSave(S),
        SimCommand.Help H => CmdHelp(H),
        SimCommand.Hist => CmdHist(),
        SimCommand.Again => CmdAgain(),
        SimCommand.Quit => new Report { Quit = true, Lines = { "bye." } },
        _ => new Report { Lines = { "that command does nothing yet." } },
    };

    // --- drive

    private Report CmdStand()
    {
        Session.Intent.TargetSpeedMps = 0.0;
        return new Report { Lines = { "standing." } };
    }

    private Report CmdWalk(SimCommand.Walk W)
    {
        Session.Intent.TargetSpeedMps = W.Kmh / 3.6;
        Session.Intent.MarchingAct = false;
        return new Report
        {
            Lines = { Formatted($"walking {W.Kmh:0.#} km/h.") },
        };
    }

    private Report CmdMarch(SimCommand.March M)
    {
        var Intent = Session.Intent;
        if (Intent.CarryOn)
            return Err("the can is in hand — the march and the carry don't " +
                "go together. Put it down first: \"carry off\" (or walk).");
        if (Intent.PackKg <= 0.0)
            return Err("Nothing to march under — put a pack on first " +
                "(\"pack 16\"), or walk.");
        if (Energy.IsRefusedForForce(Session.Body, ActKind.LoadedMarch))
            return Err("the loaded march is refused for force — the legs " +
                $"are at {Session.Body.StrengthPctOf(MuscleGroup.Legs).Value:0}%, " +
                $"it asks {Energy.DemandOf(ActKind.LoadedMarch, MuscleGroup.Legs).Value:0}.");
        Intent.TargetSpeedMps = M.Kmh / 3.6;
        Intent.MarchingAct = true;
        return new Report
        {
            Lines = { Formatted($"marching {M.Kmh:0.#} km/h under " +
                $"{Intent.PackKg:0} kg.") },
        };
    }

    private Report CmdPace(SimCommand.Pace P)
    {
        Session.Intent.TargetSpeedMps = P.Kmh / 3.6;
        if (Session.Intent.MarchingAct && Session.Intent.PackKg <= 0.0)
            Session.Intent.MarchingAct = false;
        return new Report
        {
            Lines = { Formatted($"pace {P.Kmh:0.#} km/h — " +
                $"{Session.Intent.DoingLabel}.") },
        };
    }

    private Report CmdPack(SimCommand.Pack Pk)
    {
        var Intent = Session.Intent;
        if (Pk.Kg > 0.0 && Intent.CarryOn)
            return Err("the can is in hand — put it down first: \"carry off\".");
        Intent.PackKg = Pk.Kg;
        if (Pk.Kg <= 0.0)
        {
            if (Intent.MarchingAct && Intent.TargetSpeedMps > 0.0)
                Intent.MarchingAct = false;
            return new Report { Lines = { "pack down." } };
        }
        return new Report
        {
            Lines = { Formatted($"pack on — {Pk.Kg:0.#} kg.") },
        };
    }

    private Report CmdCarry(SimCommand.Carry C)
    {
        var Intent = Session.Intent;
        if (C.On)
        {
            if (Intent.CarryOn)
                return new Report { Lines = { "the can is already in hand." } };
            if (Intent.PackKg > 0.0)
                return Err("the can goes in one hand — put the pack down " +
                    "first: \"pack 0\".");
            if (Energy.IsRefusedForForce(Session.Body, ActKind.OneHandCarry))
                return Err(Formatted(
                    $"the 20 kg carry — grip at " +
                    $"{Session.Body.StrengthPctOf(MuscleGroup.Arms).Value:0}, it " +
                    $"asks {Energy.DemandOf(ActKind.OneHandCarry, MuscleGroup.Arms).Value:0} " +
                    "— refused for force."));
            Intent.CarryOn = true;
            return new Report
            {
                Lines = { "the can is up — 20 kg in one hand, held for as " +
                    "long as it stays there." },
            };
        }
        if (!Intent.CarryOn)
            return new Report { Lines = { "the can is already down." } };
        Intent.CarryOn = false;
        return new Report { Lines = { "the can is down." } };
    }

    private Report CmdGrade(SimCommand.Grade G)
    {
        Session.Intent.GradePct = G.Pct;
        return new Report
        {
            Lines = { Formatted(G.Pct == 0.0 ? "flat ground."
                : G.Pct > 0.0 ? $"grade up {G.Pct:0.#}%."
                : $"grade down {Math.Abs(G.Pct):0.#}%.") },
        };
    }

    private Report CmdTerrain(SimCommand.Terrain T)
    {
        Session.Intent.Surface = T.Name;
        (double TerrainFrac, SpeedMps MaxSpeedMps) =
            Energy.Surfaces.TryGetValue(T.Name, out var Surface)
                ? Surface : (1.0, SpeedMps.Create(Meter.Create(6.0), Second.Create(1.0)));
        return new Report
        {
            Lines = { Formatted(
                $"terrain {T.Name} — cost ×{TerrainFrac:0.00}, " +
                $"pace capped at {MaxSpeedMps.Value * 3.6:0} km/h.") },
        };
    }

    private Report CmdFlag(bool On, string What, string Confirm)
    {
        if (What == "ladder") Session.Intent.LadderOn = On;
        else Session.Intent.FightOn = On;
        return new Report { Lines = { Confirm } };
    }

    private Report CmdJump(SimCommand.Jump J)
    {
        string? Refusal = Session.Jump();
        return Refusal is null
            ? new Report { Lines = { "jump — 5% off the legs' tank." } }
            : new Report { Lines = { Refusal }, Error = true };
    }

    private Report CmdSleep(SimCommand.Sleep S)
    {
        double Hours = S.Spec switch
        {
            SleepSpec.ForHours H => H.Hours,
            SleepSpec.UntilHour U => (U.DayHours - Session.Clock.DayHours.Value
                + 24.0) % 24.0,
            _ => 0.0,
        };
        if (Hours < 1e-9)
            return Err(Formatted(
                $"it is {PlainWords.LabelHours(Session.Clock.DayHours)} — " +
                "sleeping until then would sleep zero. Give a duration, " +
                "like sleep 8h."));
        AdvanceResult Advanced = Session.Advance(Hours, Asleep: true);
        var Report = new Report { Lines = Advanced.Lines };
        Report.Lines.Add(Formatted(
            $"slept {Hours:0.#} h to " +
            $"{PlainWords.LabelHours(Session.Clock.DayHours)}."));
        return Report;
    }

    private Report CmdFed(SimCommand.Fed F)
    {
        Session.Intent.FedOn = F.On;
        if (F.On && F.Frac is { } Frac) Session.Intent.FedFrac = Frac;
        return new Report
        {
            Lines = { !F.On
                ? "starving — the glycogen store stops refuelling."
                : F.Frac is { } Fed && Fed < 0.999
                    ? $"fed at {Fed:0.##} availability — the glycogen store refuels at that share of the fed band."
                    : "fed — the glycogen store refuels." },
        };
    }

    private Report CmdClock(SimCommand.Clock C)
    {
        Session.Clock.DayHours = TodHours.Hours(C.DayHours);
        return new Report
        {
            Lines = { Formatted(
                $"Clock set to {PlainWords.LabelHours(TodHours.Hours(C.DayHours))}. The " +
                "body's state is whatever its history made it — moving the " +
                "clock does not restore anything; it only changes the hour " +
                "(and the circadian phase).") },
        };
    }

    private Report CmdFastForward(SimCommand.FastForward F)
    {
        AdvanceResult Advanced = Session.Advance(F.Hours, Asleep: false);
        var Report = new Report { Lines = Advanced.Lines };
        Report.Lines.Add(Formatted(
            $"advanced {SpanText(F.Hours)} to " +
            $"{PlainWords.LabelHours(Session.Clock.DayHours)} — " +
            $"{Advanced.DistanceKm:0.00} km."));
        return Report;
    }

    private Report CmdStep(SimCommand.StepTicks S)
    {
        double Hours = S.Count * Session.TickSec / 3600.0;
        AdvanceResult Advanced = Session.Advance(Hours, Asleep: false);
        var Report = new Report { Lines = Advanced.Lines };
        Report.Lines.Add(Formatted(
            $"{S.Count} tick{(S.Count == 1 ? "" : "s")} to " +
            $"{PlainWords.LabelHours(Session.Clock.DayHours)} — " +
            $"{Advanced.DistanceKm:0.00} km."));
        return Report;
    }

    private Report CmdTick(SimCommand.Tick T)
    {
        Session.TickSec = T.Seconds;
        return new Report
        {
            Lines = { Formatted(T.Seconds == 1
                ? "tick set: one world-clock second per step — the diaries' convention."
                : "tick set: one world-clock minute per step — the timeline's convention.") },
        };
    }

    // --- perturb

    private Report CmdSetReserve(SimCommand.SetReserve S)
    {
        if (S.Group is { } Group)
        {
            Session.Body.ReservePctOf(ToModelGroup(Group), ReservePct.Pct(S.Pct));
            return new Report
            {
                Lines = { Formatted($"{GroupName(Group)}' tank set to " +
                    $"{S.Pct:0.#}%.") },
            };
        }
        Session.Body.SetReserveAllPct(ReservePct.Pct(S.Pct));
        return new Report
        {
            Lines = { Formatted($"all three tanks set to {S.Pct:0.#}%.") },
        };
    }

    private Report CmdSetGlycogen(SimCommand.SetGlycogen G)
    {
        Session.Body.GlycogenStorePct = GlycogenPct.Pct(G.Pct);
        return new Report
        {
            Lines = { Formatted($"glycogen set to {G.Pct:0.#}%.") },
        };
    }

    private Report CmdSetEimd(SimCommand.SetEimd E)
    {
        Session.Body.EimdPct = EimdPct.Pct(E.Pct);
        return new Report
        {
            Lines = { Formatted(E.Pct == 0.0
                ? "damage healed — eimd 0%."
                : $"eimd set to {E.Pct:0.#}%.") },
        };
    }

    private Report CmdSetStrength(SimCommand.SetStrength S)
    {
        Session.Body.StrengthPctOf(ToModelGroup(S.Group), StrengthPct.Pct(S.Pct));
        return new Report
        {
            Lines = { Formatted($"{GroupName(S.Group)}' strength set to " +
                $"{S.Pct:0.#}%.") },
        };
    }

    private Report CmdReset()
    {
        Session.Reset();
        return new Report
        {
            Lines = { "reset — fresh body, 06:00, totals zeroed." },
        };
    }

    private Report CmdNote(SimCommand.Note N)
    {
        Session.PendingNotes.Add(N.Text);
        return new Report
        {
            Lines = { "noted — it rides with the next row the session " +
                "closes; the model feels nothing." },
        };
    }

    // --- inspect

    private Report CmdCan(SimCommand.Can C) => C.Query switch
    {
        CanQuery.MarchAtKmh M => new Report
        {
            Lines = { Session.CanMarchKmh(M.Kmh) },
        },
        CanQuery.Carry => new Report { Lines = { Session.CanCarry() } },
        CanQuery.Jump => new Report { Lines = { Session.CanJump() } },
        _ => new Report { Lines = { "can what?" }, Error = true },
    };

    private Report CmdWatch(SimCommand.Watch W)
    {
        Session.WatchOn = W.On;
        Session.WatchIntervalHours = W.IntervalHours;
        return new Report
        {
            Lines = { W.On
                ? Formatted($"watch on — a row every {SpanText(W.IntervalHours)} " +
                    "of world time.")
                : "watch off." },
        };
    }

    private Report CmdLog(SimCommand.Log L)
    {
        var Events = Session.Events;
        if (Events.Count == 0)
            return new Report { Lines = { "the act log is empty — nothing " +
                "has latched yet." } };
        int Count = L.Count ?? Events.Count;
        return new Report
        {
            Lines = Events.Skip(Math.Max(0, Events.Count - Count))
                .Select(E => E.ToString()).ToList(),
        };
    }

    private Report CmdExport(SimCommand.Export E)
    {
        if (!TrySanitizeName(E.Name, out string Error))
            return Err(Error);
        Directory.CreateDirectory(ArtifactsDir);
        string Path = System.IO.Path.Combine(ArtifactsDir, $"{E.Name}.md");
        var Lines = new StringBuilder();
        if (E.Kind == ExportKind.Timeline)
            WriteTimelineExport(Lines, E.Name);
        else
            WriteDiaryExport(Lines, E.Name);
        File.WriteAllText(Path, Lines.ToString());
        return new Report
        {
            Lines = { Formatted(
                $"wrote the {(E.Kind == ExportKind.Timeline ? "timeline" : "diary")} " +
                $"export to {Path}") },
            Path = Path,
        };
    }

    private void WriteTimelineExport(StringBuilder Lines, string Name)
    {
        Lines.AppendLine($"# {Name} — body state by session row");
        TimelineTable.OpenTable(Lines, $"bench session — {Name}");
        foreach (BenchRow Row in Session.Rows)
        {
            string Time = Row.StartLabel == Row.EndLabel
                ? Row.StartLabel : $"{Row.StartLabel}–{Row.EndLabel}";
            TimelineTable.Row(Lines, Time, Row.Doing, Row.AvgSpeedKmh,
                Row.EndGlycogenPct, Row.EndCeilingPct, Row.EndEimdPct,
                Row.EndLegsPct, Row.AvgWatts[0],
                Row.EndArmsPct, Row.AvgWatts[1],
                Row.EndTrunkPct, Row.AvgWatts[2],
                Row.EndStrengthPct, Row.EndCappedCount);
        }
    }

    private void WriteDiaryExport(StringBuilder Lines, string Name)
    {
        Lines.AppendLine("---");
        Lines.AppendLine();
        Lines.AppendLine($"# {Name}");
        Lines.AppendLine();
        DiaryTable.OpenTable(Lines);
        foreach (BenchRow Row in Session.Rows)
        {
            if (Row.Asleep)
            {
                // The night's row renders the graded self-report the wake
                // state carries — PlainWords.Legs at the row's close, the
                // same band the next morning's row opens with, never an
                // automatic "legs fine" — and nothing else: one felt
                // statement, identical to the harness's sleep row.
                DiaryTable.SleepRow(Lines, Row.StartLabel, Row.EndLabel,
                    Row.LegsText);
                continue;
            }
            double MovingMinutes = Row.DistanceKm > 0.001
                ? Row.SpanHours * 60.0 : 0.0;
            DiaryTable.Hour(Lines,
                Row.StartLabel == Row.EndLabel
                    ? Row.StartLabel : $"{Row.StartLabel}–{Row.EndLabel}",
                Row.Terrain, Row.LoadKg, Row.DistanceKm, MovingMinutes,
                Row.Notes.Length > 0 ? Row.Notes : "—", Row.LegsText);
        }
    }

    // --- snapshots, forks, compare

    private Report CmdSnap(SimCommand.Snap S)
    {
        if (!TrySanitizeName(S.Name, out string Error))
            return Err(Error);
        var Fields = Snapshots.Capture(Session);
        _snaps[S.Name] = Fields;
        Directory.CreateDirectory(System.IO.Path.Combine(ArtifactsDir,
            "snaps"));
        string Path = System.IO.Path.Combine(ArtifactsDir, "snaps",
            $"{S.Name}.txt");
        Snapshots.SaveFile(Path, Fields);
        return new Report
        {
            Lines = { Formatted(
                $"snap {S.Name} taken — {Fields.Count} fields, at " +
                $"{PlainWords.LabelHours(Session.Clock.DayHours)} {Session.DayLabel}. " +
                $"Written to {Path}") },
            Path = Path,
        };
    }

    private Report CmdLoadSnap(SimCommand.LoadSnap L)
    {
        var Fields = FindSnap(L.Name);
        if (Fields is null)
            return Err($"no snapshot called \"{L.Name}\" — \"snaps\" lists them.");
        Snapshots.Restore(Session, Fields);
        return new Report
        {
            Lines = { Formatted(
                $"loaded {L.Name} — back at " +
                $"{PlainWords.LabelHours(Session.Clock.DayHours)} " +
                $"{Session.DayLabel}.") },
        };
    }

    private Report CmdSnaps()
    {
        var Names = _snaps.Keys
            .Union(SnapFileNames(), StringComparer.Ordinal).ToList();
        if (Names.Count == 0)
            return new Report { Lines = { "no snapshots yet — take one " +
                "with \"snap <name>\"." } };
        return new Report { Lines = Names.Select(N => $"  {N}").ToList() };
    }

    private IEnumerable<string> SnapFileNames()
    {
        string Dir = System.IO.Path.Combine(ArtifactsDir, "snaps");
        if (!Directory.Exists(Dir)) yield break;
        foreach (string File in Directory.GetFiles(Dir, "*.txt"))
            yield return System.IO.Path.GetFileNameWithoutExtension(File);
    }

    private SortedDictionary<string, string>? FindSnap(string Name)
    {
        if (_snaps.TryGetValue(Name, out var Fields)) return Fields;
        string Path = System.IO.Path.Combine(ArtifactsDir, "snaps",
            $"{Name}.txt");
        return File.Exists(Path) ? Snapshots.LoadFile(Path) : null;
    }

    private Report CmdFork(SimCommand.Fork F)
    {
        var Fields = FindSnap(F.SnapName);
        if (Fields is null)
            return Err($"no snapshot called \"{F.SnapName}\" — \"snaps\" " +
                "lists them.");
        string Name = F.AsSession ?? FreeSessionName();
        _sessions[Name] = new BenchSession();
        Snapshots.Restore(_sessions[Name], Fields);
        _active = Name;
        return new Report
        {
            Lines = { Formatted(
                $"forked {F.SnapName} into session {Name} — the clone is " +
                "active; the session you came from is frozen at the fork.") },
        };
    }

    private string FreeSessionName()
    {
        for (char C = 'a'; C <= 'z'; C++)
            if (!_sessions.ContainsKey(C.ToString())) return C.ToString();
        return $"s{_sessions.Count}";
    }

    private Report CmdSessions()
    {
        var Lines = _sessions
            .OrderBy(P => P.Key, StringComparer.Ordinal)
            .Select(P => P.Key == _active ? $"  {P.Key}  ← active"
                : $"  {P.Key}")
            .ToList();
        return new Report { Lines = Lines };
    }

    private Report CmdUse(SimCommand.Use U)
    {
        if (!_sessions.ContainsKey(U.Name))
            return Err($"no session called \"{U.Name}\" — \"sessions\" lists them.");
        _active = U.Name;
        return new Report
        {
            Lines = { $"on session {U.Name} now." },
        };
    }

    private Report CmdDrop(SimCommand.Drop D)
    {
        if (D.Name == _active)
            return Err($"{D.Name} is the active session — \"use\" another " +
                "before dropping it.");
        if (!_sessions.ContainsKey(D.Name))
            return Err($"no session called \"{D.Name}\".");
        _sessions.Remove(D.Name);
        return new Report
        {
            Lines = { $"dropped {D.Name} — its snapshots stay." },
        };
    }

    private Report CmdCompare(SimCommand.Compare C)
    {
        if (!_sessions.TryGetValue(C.A, out var A))
            return Err($"no session called \"{C.A}\".");
        if (!_sessions.TryGetValue(C.B, out var B))
            return Err($"no session called \"{C.B}\".");
        return RunCompare(A, B);
    }

    private Report RunCompare(BenchSession A, BenchSession B)
    {
        string? Mismatch = Compare.TickMismatch(A, B);
        if (Mismatch is not null) return Err(Mismatch);
        (List<string> Lines, string Summary) = Compare.Run(A, B);
        var Report = new Report { Lines = Lines };
        Report.Lines.Add(Summary);
        return Report;
    }

    private Report CmdAb(SimCommand.Ab A)
    {
        string? PathA = ResolveScript(A.ScriptA);
        string? PathB = ResolveScript(A.ScriptB);
        if (PathA is null)
            return Err($"no script called \"{A.ScriptA}\" — scenarios live " +
                $"in {ScenariosDir}/, or give a path.");
        if (PathB is null)
            return Err($"no script called \"{A.ScriptB}\" — scenarios live " +
                $"in {ScenariosDir}/, or give a path.");
        var Fields = FindSnap(A.SnapName);
        if (Fields is null)
            return Err($"no snapshot called \"{A.SnapName}\" — \"snaps\" " +
                "lists them.");

        var SessionA = new BenchSession();
        var SessionB = new BenchSession();
        Snapshots.Restore(SessionA, Fields);
        Snapshots.Restore(SessionB, Fields);
        _sessions["ab-a"] = SessionA;
        _sessions["ab-b"] = SessionB;
        Report RunA = RunScriptFile(SessionA, PathA);
        Report RunB = RunScriptFile(SessionB, PathB);
        var Report = new Report();
        Report.Lines.Add($"a: {A.ScriptA}");
        Report.Lines.AddRange(RunA.Lines);
        Report.Lines.Add($"b: {A.ScriptB}");
        Report.Lines.AddRange(RunB.Lines);
        (List<string> Table, string Summary) = Compare.Run(SessionA,
            SessionB);
        Report.Lines.Add("");
        Report.Lines.AddRange(Table);
        Report.Lines.Add(Summary);
        return Report;
    }

    // --- scenarios

    private Report CmdRun(SimCommand.Run R)
    {
        string? Path = ResolveScript(R.NameOrPath);
        if (Path is null)
            return Err($"no scenario called \"{R.NameOrPath}\" — scenarios " +
                $"live in {ScenariosDir}/, or give a path.");
        return RunScriptFile(Session, Path);
    }

    private string? ResolveScript(string NameOrPath)
    {
        if (File.Exists(NameOrPath)) return NameOrPath;
        string InScenarios = System.IO.Path.Combine(ScenariosDir,
            $"{NameOrPath}.bench");
        return File.Exists(InScenarios) ? InScenarios : null;
    }

    /// <summary>Runs a script file through one session, line by line. A
    /// failing line stops the run with the plain error.</summary>
    private Report RunScriptFile(BenchSession Target, string Path)
    {
        BenchScript Script = ScriptFile.Load(Path);
        var Lines = new List<string>();
        BenchSession Saved = Session;
        SetActiveSessionObject(Target);
        try
        {
            if (Script.Title is { } Title)
                Lines.Add($"— {Title}");
            foreach (string Command in Script.Commands)
            {
                Report Step = Execute(Command);
                Lines.Add($"> {Command}");
                Lines.AddRange(Step.Lines);
                if (Step.Error)
                {
                    Lines.Add("the script stopped here.");
                    return new Report
                    {
                        Lines = Lines,
                        Error = true,
                    };
                }
            }
        }
        finally
        {
            SetActiveSessionObject(Saved);
        }
        return new Report { Lines = Lines };
    }

    // The script runner aims a run at a specific session without disturbing
    // the active one; the session registry keeps the aiming honest.
    private void SetActiveSessionObject(BenchSession Target)
    {
        foreach (var Pair in _sessions)
            if (ReferenceEquals(Pair.Value, Target))
            {
                _active = Pair.Key;
                return;
            }
        string Name = FreeSessionName();
        _sessions[Name] = Target;
        _active = Name;
    }

    private Report CmdSave(SimCommand.Save S)
    {
        if (!TrySanitizeName(S.Name, out string Error))
            return Err(Error);
        var Commands = _history.Where(H =>
        {
            string[] Tokens = H.Split(' ',
                StringSplitOptions.RemoveEmptyEntries);
            string Verb = Tokens.Length > 0
                ? Tokens[0].ToLowerInvariant() : "";
            return !MetaVerbs.Contains(Verb);
        }).ToList();
        Directory.CreateDirectory(System.IO.Path.Combine(ArtifactsDir,
            "scripts"));
        string Path = System.IO.Path.Combine(ArtifactsDir, "scripts",
            $"{S.Name}.bench");
        ScriptFile.Save(Path, $"bench script — {S.Name}", Commands);
        return new Report
        {
            Lines = { Formatted(
                $"saved {Commands.Count} commands to {Path}") },
            Path = Path,
        };
    }

    // --- meta

    private Report CmdHelp(SimCommand.Help H)
    {
        if (H.Verb is null)
        {
            var Lines = new List<string>
            {
                "drive     stand | walk <kmh> | march <kmh> | pace <kmh> | " +
                    "pack <kg> | carry on|off",
                "          grade <pct> (up 8 / down 15) | terrain <name> | " +
                    "ladder on|off | fight on|off",
                "          jump | sleep [8h | until 06:00] | wake | fed | " +
                    "starve | clock <hh:mm>",
                "          ff <2h | 30m | 1h30m> | step [n] | play [mult] / " +
                    "stop | tick <1s|1min>",
                "perturb   set legs|arms|trunk <pct> | set tanks <pct> | " +
                    "set glycogen <pct>",
                "          set eimd <pct> | set strength <group> <pct> | " +
                    "reset | note <text>",
                "inspect   state | can march <kmh> / carry / jump | " +
                    "watch [every 15m] / watch off",
                "          log [n] | export timeline|diary <name>",
                "sessions  snap <name> | load <name> | snaps | fork <name> " +
                    "[as <session>]",
                "          sessions | use <a> | drop <a> | compare <a> <b>",
                "          ab <scriptA> vs <scriptB> from <snap>",
                "scripts   run <name> | save <name>",
                "meta      help [verb] | hist | again | quit",
            };
            return new Report { Lines = Lines };
        }
        string Verb = H.Verb.ToLowerInvariant();
        if (HelpDetails.ContainsKey(Verb))
            return new Report { Lines = HelpDetails[Verb].Split('\n').ToList() };
        return Err($"no help for \"{H.Verb}\" — \"help\" lists the groups.");
    }

    private static readonly Dictionary<string, string> HelpDetails = new()
    {
        ["march"] = "march <kmh> — the loaded march: the pack on your back " +
            "bills the march on the legs and its carriage on the trunk. Needs " +
            "a pack; refuses the can in hand.\nmarch 6.5",
        ["walk"] = "walk <kmh> — plain walking, the walk on the legs, the " +
            "grade choosing the row. Walks with the can in hand too.\nwalk 4",
        ["ff"] = "ff <dur> — advance world time; 2h, 30m, 1h30m. Events " +
            "print as they fire, watch rows if watch is on.\nff 4h",
        ["sleep"] = "sleep [8h | until 06:00] — a night: the world clock " +
            "runs 20x, the tanks snap to their ceilings on waking.\nsleep 8h",
        ["can"] = "can march <kmh> / carry / jump — what the body can still " +
            "do, from the model's own reads.\ncan march 6.5",
        ["watch"] = "watch [every 15m] / watch off — timeline-format rows " +
            "while time advances.\nwatch every 15m",
        ["set"] = "set writes the state by hand: set legs 50, set tanks 30, " +
            "set glycogen 40, set eimd 0 (heals), set strength arms 60.\n" +
            "set legs 2",
        ["snap"] = "snap <name> — the whole session to memory and to " +
            "artifacts/bench/snaps/<name>.txt, plain key=value.\nsnap before-lunch",
        ["fork"] = "fork <name> [as <session>] — clone a snapshot into a new " +
            "session; the clone becomes active, the past stays put.\n" +
            "fork before-lunch as b",
        ["ab"] = "ab <scriptA> vs <scriptB> from <snap> — two scripts from " +
            "one snapshot, fresh sessions, one delta print.\n" +
            "ab road.bench vs sand.bench from fresh",
    };

    private Report CmdHist()
    {
        if (_history.Count == 0)
            return new Report { Lines = { "no commands yet." } };
        var Lines = _history
            .Skip(Math.Max(0, _history.Count - 50))
            .Select((H, I) => $"  {Math.Max(0, _history.Count - 50) + I + 1}  {H}")
            .ToList();
        return new Report { Lines = Lines };
    }

    private Report CmdAgain()
    {
        if (_lastLine is null)
            return new Report { Lines = { "nothing to repeat yet." } };
        (SimCommand? Command, List<string>? Error) = CommandParser.Parse(
            _lastLine);
        if (Error is not null)
            return new Report { Lines = Error, Error = true };
        return Dispatch(Command!);
    }

    // --- helpers

    private static Report Err(string Line)
        => new() { Lines = { Line }, Error = true };

    private static string GroupName(BenchGroup Group)
        => Group switch
        {
            BenchGroup.Arms => "arms",
            BenchGroup.Trunk => "trunk",
            _ => "legs",
        };

    private static MuscleGroup ToModelGroup(BenchGroup Group)
        => Group switch
        {
            BenchGroup.Arms => MuscleGroup.Arms,
            BenchGroup.Trunk => MuscleGroup.Trunk,
            _ => MuscleGroup.Legs,
        };

    private static string SpanText(double Hours)
        => Hours >= 1.0
            ? $"{Hours:0.#} h"
            : $"{Hours * 60.0:0} m";

    private static bool TrySanitizeName(string Name, out string Error)
    {
        Error = "";
        if (Name.Length == 0)
        {
            Error = "a name is at least one character.";
            return false;
        }
        foreach (char C in Name)
            if (!char.IsLetterOrDigit(C) && C != '-' && C != '_' && C != '.')
            {
                Error = $"\"{Name}\" isn't a name I can write to disk — use " +
                    "letters, digits, dashes, or underscores.";
                return false;
            }
        if (Name.StartsWith(".", StringComparison.Ordinal))
        {
            Error = "a name doesn't start with a dot.";
            return false;
        }
        return true;
    }

    private static string Formatted(string Text) => Text;
}
