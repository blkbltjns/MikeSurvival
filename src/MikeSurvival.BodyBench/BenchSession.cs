using System.Globalization;
using MikeSurvival.Model;

namespace MikeSurvival.BodyBench;

/// <summary>One session row: a stretch of world time under one intent, closed
/// by the command that moved the clock. It carries the observable facts the
/// diary and timeline formats render — the span, the act, the load, the
/// distance, the notes — plus the end-of-span state and the span's average
/// load in watts, captured when the row closed.</summary>
public sealed class BenchRow
{
    public string StartLabel = "";
    public string EndLabel = "";
    public string Doing = "";
    public string Terrain = "road";
    public double LoadKg;
    public double DistanceKm;
    public double SpanHours;
    public bool Asleep;
    public string Notes = "";
    public double EndGlycogenPct;
    public double EndCeilingPct;
    public double EndEimdPct;
    public double EndLegsPct;
    public double EndArmsPct;
    public double EndBackPct;
    public double EndStrengthPct;
    public int EndCappedCount;
    public double AvgSpeedKmh;
    public double[] AvgWatts = new double[3];
    public string LegsText = "";
}

/// <summary>One per-tick history point, for the compare grid.</summary>
public sealed record BenchHistoryPoint(
    double ElapsedHours, double GlycogenPct, double LegsPct, double ArmsPct,
    double BackPct, double StrengthPct, double DistanceKm, double SpeedKmh,
    int CappedCount, double EimdPct);

/// <summary>What an advance produced: the act-log lines and watch rows it
/// emitted, and the distance it covered. Refused when a tick's act was
/// refused at initiation — the refusal advanced no world time.</summary>
public sealed class AdvanceResult
{
    public List<string> Lines = new();
    public double DistanceKm;
    public bool Refused;
}

/// <summary>One bench session: a body, a world clock, the survivor's intent,
/// the tick, the totals, the rows and the act log. Everything the commands
/// mutate lives here; two sessions never share state, which is what fork and
/// compare stand on.</summary>
public sealed class BenchSession
{
    public BodyState Body { get; private set; } = new();
    public WorldClock Clock { get; private set; } = new(HourOfDay.Hours(6.0));
    public BenchIntent Intent { get; private set; } = new();

    /// <summary>The tick in world-clock seconds: 1 steps like the diaries,
    /// 60 like the timeline.</summary>
    public double TickSec { get; set; } = 1.0;

    /// <summary>World-clock hours since the session started.</summary>
    public double ElapsedHours { get; private set; }

    /// <summary>Distance covered since the session started, in km.</summary>
    public double DistanceKmTotal { get; private set; }

    public bool WatchOn { get; set; }
    public double WatchIntervalHours { get; set; } = 0.25;

    /// <summary>The session's rows, one per advance, in order.</summary>
    public List<BenchRow> Rows { get; } = new();

    /// <summary>The act log, oldest first.</summary>
    public List<BenchEvent> Events { get; } = new();

    /// <summary>Per-tick history for the compare grid.</summary>
    public List<BenchHistoryPoint> History { get; } = new();

    /// <summary>Notes waiting to attach to the next closed row.</summary>
    public List<string> PendingNotes { get; } = new();

    /// <summary>The body over the session's <see cref="Body"/> state: it runs
    /// the tick's step and the jump, and is rebuilt whenever the session's
    /// state instance is replaced.</summary>
    private Body _body;
    private BodyState _prevBody = new();
    private double _prevCreditedPaceKmh;
    private bool _wasPaceHeld;
    private readonly double[] _lastTickWatts = new double[3];

    // The row under construction.
    private double _rowStartHours;
    private double _rowStartElapsed;
    private double _rowStartDistanceKm;
    private readonly double[] _rowWattsSum = new double[3];
    private readonly double[] _watchWattsSum = new double[3];
    private double _rowSpeedSumMps;
    private double _watchSpeedSumMps;
    private double _rowSteps;
    private double _watchSteps;
    private double _nextWatchElapsed;

    public BenchSession()
    {
        _body = new Body(Body);
        OpenRow();
    }

    /// <summary>The session's day: whole world-clock days elapsed, from 1.</summary>
    public int Day => (int)Math.Floor(ElapsedHours / 24.0) + 1;

    /// <summary>The day label: "day 1".</summary>
    public string DayLabel => $"day {Day}";

    /// <summary>Fresh body, clock 06:00, totals zeroed, log and rows cleared.</summary>
    public void Reset()
    {
        Body = new BodyState();
        _body = new Body(Body);
        Clock = new WorldClock(HourOfDay.Hours(6.0));
        Intent = new BenchIntent();
        ElapsedHours = 0.0;
        DistanceKmTotal = 0.0;
        Rows.Clear();
        Events.Clear();
        History.Clear();
        PendingNotes.Clear();
        _prevBody = Body.Clone();
        _prevCreditedPaceKmh = 0.0;
        _wasPaceHeld = false;
        _lastTickWatts[0] = _lastTickWatts[1] = _lastTickWatts[2] = 0.0;
        _nextWatchElapsed = 0.0;
        OpenRow();
    }

    /// <summary>Whether the body is moving under the current intent: a pace
    /// asked for, awake, on foot.</summary>
    public bool IsMoving => !Intent.Asleep && !Intent.LadderOn
        && !Intent.FightOn && Intent.AskedPaceMps > 0.0;

    /// <summary>Restores a snapshot's pieces exactly: the body, the clock, the
    /// intent, the tick, and the totals. Nothing recovers, nothing is
    /// re-derived; the act log and rows of the snapshot are not carried.</summary>
    internal void RestoreState(BodyState Body, WorldClock Clock,
        BenchIntent Intent, double ElapsedHours, double DistanceKm,
        double TickSec, bool WatchOn, double WatchIntervalHours)
    {
        this.Body = Body;
        _body = new Body(this.Body);
        this.Clock = Clock;
        this.Intent = Intent;
        this.ElapsedHours = ElapsedHours;
        this.DistanceKmTotal = DistanceKm;
        this.TickSec = TickSec;
        this.WatchOn = WatchOn;
        this.WatchIntervalHours = WatchIntervalHours;
        History.Clear();
        Rows.Clear();
        PendingNotes.Clear();
        _prevBody = this.Body.Clone();
        _prevCreditedPaceKmh = 0.0;
        _wasPaceHeld = false;
        _lastTickWatts[0] = _lastTickWatts[1] = _lastTickWatts[2] = 0.0;
        _nextWatchElapsed = 0.0;
        OpenRow();
    }

    /// <summary>Advances world time by the given hours, asleep or awake,
    /// stepping the model once per tick and returning what the ticks produced:
    /// act-log lines, watch rows, and a closing summary. The advance closes
    /// its session row unless closeRow is false — the play loop paces many
    /// small advances and closes one row at the end.</summary>
    public AdvanceResult Advance(double HoursToAdvance, bool Asleep,
        bool CloseRow = true)
    {
        var Result = new AdvanceResult();
        double RemainingSec = HoursToAdvance * 3600.0;
        while (RemainingSec > 1e-9)
        {
            double WorldStepSec = Math.Min(RemainingSec, TickSec);
            if (StepOnce(WorldStepSec, Asleep, Result))
                break;   // the refusal advanced no world time; the advance stops
            RemainingSec -= WorldStepSec;
        }
        if (CloseRow)
        {
            Result.DistanceKm = DistanceKmTotal - _rowStartDistanceKm;
            CloseRowNow();
            Intent.Asleep = false;
        }
        return Result;
    }

    /// <summary>Closes the row under construction after a chunked advance.</summary>
    public void CloseOpenRow()
    {
        CloseRowNow();
        Intent.Asleep = false;
    }

    /// <summary>One tick: advance the clock by WorldStepSec of world time,
    /// step the body, account the distance, derive events, record history.
    /// The act the intent names is checked for refusal before the clock moves
    /// — a refused attempt advances no world time and changes nothing — and
    /// the return says the advance must stop.</summary>
    private bool StepOnce(double WorldStepSec, bool Asleep, AdvanceResult Result)
    {
        Intent.Asleep = Asleep;
        string Refusal = TickRefusal(Asleep);
        if (Refusal.Length > 0)
        {
            BenchEvent Stamped = new(PlainWords.LabelHours(Clock.HourOfDay),
                Refusal + " — the act does not start, and no world time passes.");
            Events.Add(Stamped);
            Result.Lines.Add(Stamped.ToString());
            Result.Refused = true;
            return true;
        }
        Second RealSeconds = WorldClock.RealSecondsFor(
            WorldSeconds.Seconds(WorldStepSec), Asleep);
        WorldHours ElapsedWorldHours = Clock.Advance(RealSeconds, Asleep);
        PerformResult Tick = PerformTick(Asleep,
            Intent.BuildContext(Clock.HourOfDay), ElapsedWorldHours);
        MikeSurvival.Model.Snapshot Snap = Tick.Tick!;

        bool MovingInput = Asleep ? false : IsMoving;
        double DistanceStepKm = Snap.SpeedMps.Value * ElapsedWorldHours.Value * 3600.0
            / 1000.0;
        DistanceKmTotal += DistanceStepKm;
        ElapsedHours = Math.Round(ElapsedHours + ElapsedWorldHours.Value, 9);
        _rowSteps += 1.0;
        _watchSteps += 1.0;
        double CreditedKmh = Snap.SpeedMps.Value * 3.6;
        _rowSpeedSumMps += Snap.SpeedMps.Value;
        _watchSpeedSumMps += Snap.SpeedMps.Value;
        PowerW[] GroupWatts = BodyState.SplitWatts(Snap.EffortWatts,
            Intent.FightOn ? ActClass.Fight : ActClass.Locomotion);
        for (int i = 0; i < 3; i++)
        {
            _rowWattsSum[i] += GroupWatts[i].Value;
            _watchWattsSum[i] += GroupWatts[i].Value;
            _lastTickWatts[i] = GroupWatts[i].Value;
        }

        // Events: the diff between the body before the tick and now.
        bool PaceHeldNow = Intent.AskedPaceMps > 0.0 && !Asleep
            && CreditedKmh < Intent.AskedPaceMps * 3.6 - 0.01;
        List<BenchEvent> TickEvents = BenchEvents.Derive(_prevBody, Body,
            _prevCreditedPaceKmh, CreditedKmh, Intent.AskedPaceMps * 3.6,
            _wasPaceHeld, MovingInput);
        foreach (BenchEvent TickEvent in TickEvents)
        {
            BenchEvent Stamped = TickEvent with
            {
                TimeLabel = PlainWords.LabelHours(Clock.HourOfDay),
            };
            Events.Add(Stamped);
            Result.Lines.Add(Stamped.ToString());
        }
        _prevBody = Body.Clone();
        _prevCreditedPaceKmh = CreditedKmh;
        _wasPaceHeld = PaceHeldNow;

        History.Add(new BenchHistoryPoint(ElapsedHours, Body.GlycogenStorePct.Value,
            Body.ReserveLegsPct.Value, Body.ReserveArmsPct.Value, Body.ReserveBackPct.Value,
            Body.StrengthLevelLegsPct.Value, DistanceKmTotal, CreditedKmh,
            CappedCount(), Body.EimdPct.Value));

        // Watch rows on the session's grid.
        if (_nextWatchElapsed <= 0.0)
            _nextWatchElapsed = WatchIntervalHours;
        while (WatchOn && ElapsedHours >= _nextWatchElapsed - 1e-9)
        {
            Result.Lines.Add(WatchLine());
            _watchWattsSum[0] = _watchWattsSum[1] = _watchWattsSum[2] = 0.0;
            _watchSpeedSumMps = 0.0;
            _watchSteps = 0.0;
            _nextWatchElapsed += WatchIntervalHours;
        }
        return false;
    }

    /// <summary>The refusal the intent's act would face at this tick's
    /// initiation, or the empty string when it is available. Asleep, nothing
    /// is attempted: the sleep ticks bill whatever the intent holds — a can
    /// in hand keeps its hold — and face no gate.</summary>
    private string TickRefusal(bool Asleep)
    {
        if (Asleep) return "";
        if (Intent.FightOn) return _body.RefusalReason(Intent.FightAct());
        if (Intent.LadderOn) return _body.RefusalReason(Intent.LadderAct());
        if (Intent.AskedPaceMps > 0.0)
        {
            return Intent.MarchingAct ? _body.RefusalReason(Intent.MarchAct())
                : Intent.CarryOn ? _body.RefusalReason(Intent.CarryAct())
                : _body.RefusalReason(Intent.WalkAct());
        }
        return Intent.CarryOn ? _body.RefusalReason(Intent.CarryAct()) : "";
    }

    /// <summary>The act the intent names, performed on the tick. Fight and
    /// the ladder take precedence; asleep, the intent bills whatever it holds
    /// and moves nothing; on foot, the march, walk or carry the pace and the
    /// can name; otherwise standing.</summary>
    private PerformResult PerformTick(bool Asleep, SimContext Ctx,
        WorldHours ElapsedWorldHours)
    {
        if (Intent.FightOn)
            return _body.Perform(Intent.FightAct(), Ctx, ElapsedWorldHours);
        if (Intent.LadderOn && !Asleep)
            return _body.Perform(Intent.LadderAct(), Ctx, ElapsedWorldHours);
        if (Asleep)
            return Intent.CarryOn
                ? _body.Perform(Intent.CarryAct(), Ctx, ElapsedWorldHours)
                : _body.Perform(Intent.StandAct(), Ctx, ElapsedWorldHours);
        if (Intent.AskedPaceMps > 0.0)
        {
            return Intent.MarchingAct
                ? _body.Perform(Intent.MarchAct(), Ctx, ElapsedWorldHours)
                : Intent.CarryOn
                    ? _body.Perform(Intent.CarryAct(), Ctx, ElapsedWorldHours)
                    : _body.Perform(Intent.WalkAct(), Ctx, ElapsedWorldHours);
        }
        return Intent.CarryOn
            ? _body.Perform(Intent.CarryAct(), Ctx, ElapsedWorldHours)
            : _body.Perform(Intent.StandAct(), Ctx, ElapsedWorldHours);
    }

    private int CappedCount()
    {
        int Count = 0;
        foreach (MuscleGroup Group in Body.Groups)
            if (Group.Exhausted || Group.PaceCapHeld)
                Count++;
        return Count;
    }

    /// <summary>The watch table's columns, shared by the console header and
    /// every row so the two always align.</summary>
    internal static readonly (string Label, int Width, bool Left)[] WatchColumns =
    {
        ("time", 5, true), ("doing", 8, true), ("km/h", 6, false),
        ("gly%", 6, false), ("ceil%", 6, false), ("eimd", 5, false),
        ("legs %", 7, false), ("legs W of limit", 15, false),
            ("arms %", 7, false), ("arms W of limit", 15, false),
            ("back %", 7, false), ("back W of limit", 15, false),
            ("strength %", 9, false), ("held back", 9, false),
    };

    /// <summary>The console watch header, aligned to <see cref="WatchLine"/>.</summary>
    public static string WatchHeader()
    {
        var Cells = WatchColumns.Select(c => c.Left
            ? c.Label.PadRight(c.Width) : c.Label.PadLeft(c.Width));
        return string.Join("  ", Cells);
    }

    /// <summary>The console watch row: the timeline's columns, one line.</summary>
    private string WatchLine()
    {
        double Steps = _watchSteps > 0.0 ? _watchSteps : 1.0;
        string Doing = Intent.DoingLabel;
        double SpeedKmh = _watchSpeedSumMps / Steps * 3.6;
        string[] Cells =
        {
            PlainWords.LabelHours(Clock.HourOfDay),
            Doing,
            Fmt(SpeedKmh, "0.0"),
            Fmt(Body.GlycogenStorePct.Value, "0.0"),
            Fmt(Body.CeilingPct(GroupKind.Legs).Value, "0.0"),
            Fmt(Body.EimdPct.Value, "0.0"),
            Fmt(Body.ReserveLegsPct.Value, "0.0"),
            TimelineTable.WattsAgainstLimit(_watchWattsSum[0] / Steps,
                GroupKind.Legs),
            Fmt(Body.ReserveArmsPct.Value, "0.0"),
            TimelineTable.WattsAgainstLimit(_watchWattsSum[1] / Steps,
                GroupKind.Arms),
            Fmt(Body.ReserveBackPct.Value, "0.0"),
            TimelineTable.WattsAgainstLimit(_watchWattsSum[2] / Steps,
                GroupKind.Back),
            Fmt(Body.StrengthLevelLegsPct.Value, "0.0"),
            CappedCount() > 0 ? CappedCount().ToString() : "—",
        };
        var Out = new System.Text.StringBuilder();
        for (int i = 0; i < Cells.Length; i++)
        {
            if (i > 0) Out.Append("  ");
            Out.Append(WatchColumns[i].Left
                ? Cells[i].PadRight(WatchColumns[i].Width)
                : Cells[i].PadLeft(WatchColumns[i].Width));
        }
        return Out.ToString();
    }

    private static string Fmt(double Value, string Format)
        => Value.ToString(Format, CultureInfo.InvariantCulture);

    /// <summary>Closes the row under construction and opens the next.</summary>
    private void CloseRowNow()
    {
        var Row = new BenchRow
        {
            StartLabel = PlainWords.LabelHours(HourOfDay.Hours(_rowStartHours)),
            EndLabel = PlainWords.LabelHours(Clock.HourOfDay),
            Doing = Intent.DoingLabel,
            Terrain = Intent.Surface,
            LoadKg = Intent.LoadKg.Value,
            DistanceKm = DistanceKmTotal - _rowStartDistanceKm,
            SpanHours = ElapsedHours - _rowStartElapsed,
            Asleep = Intent.Asleep,
            Notes = string.Join("; ", PendingNotes),
            EndGlycogenPct = Body.GlycogenStorePct.Value,
            EndCeilingPct = Body.CeilingPct(GroupKind.Legs).Value,
            EndEimdPct = Body.EimdPct.Value,
            EndLegsPct = Body.ReserveLegsPct.Value,
            EndArmsPct = Body.ReserveArmsPct.Value,
            EndBackPct = Body.ReserveBackPct.Value,
            EndStrengthPct = Body.StrengthLevelLegsPct.Value,
            EndCappedCount = CappedCount(),
            AvgSpeedKmh = _rowSteps > 0.0
                ? _rowSpeedSumMps / _rowSteps * 3.6 : 0.0,
            AvgWatts = new[]
            {
                _rowWattsSum[0] / Math.Max(_rowSteps, 1.0),
                _rowWattsSum[1] / Math.Max(_rowSteps, 1.0),
                _rowWattsSum[2] / Math.Max(_rowSteps, 1.0),
            },
            LegsText = !IsMoving
                ? PlainWords.Legs(Body)
                : $"{PlainWords.Legs(Body)}; {PlainWords.Capability(Body)}",
        };
        PendingNotes.Clear();
        Rows.Add(Row);
        OpenRow();
    }

    private void OpenRow()
    {
        _rowStartHours = Clock.HourOfDay.Value;
        _rowStartElapsed = ElapsedHours;
        _rowStartDistanceKm = DistanceKmTotal;
        _rowWattsSum[0] = _rowWattsSum[1] = _rowWattsSum[2] = 0.0;
        _rowSpeedSumMps = 0.0;
        _rowSteps = 0.0;
    }

    /// <summary>A jump: 5% off the legs' tank, or the plain reason it is
    /// refused.</summary>
    public string? Jump()
    {
        PerformResult Result = _body.Perform(new Jump(),
            Intent.BuildContext(Clock.HourOfDay), WorldHours.FromRaw(0.0));
        if (Result.Performed)
        {
            Events.Add(new BenchEvent(PlainWords.LabelHours(Clock.HourOfDay),
                "jump — 5% off the legs' tank."));
            return null;
        }
        if (Body.ExhaustedOf(GroupKind.Legs))
            return "no jump — the legs are exhausted.";
        if (Body.Glycogen.OutOfFuel)
            return "no jump — out of fuel.";
        return "no jump — the jump would take the legs' usable reserve past " +
            $"the {Energy.ExhaustionEntryPct.Value:0}% floor.";
    }

    /// <summary>The state dump, the bench's one screen: clock and day, the act
    /// and load, the pace against what holds it, the fuel store, the damage,
    /// one line per muscle group, the flags, and the capability report.</summary>
    public string StateDump()
    {
        var Out = new System.Text.StringBuilder();
        double AskedKmh = Intent.AskedPaceMps * 3.6;
        string LoadText = Intent.CarryOn
            ? $"{Fmt(BenchIntent.WaterCanKg, "0")} kg can in one hand"
            : Intent.PackKg > 0.0 ? $"{Fmt(Intent.PackKg, "0")} kg pack"
            : "no load";
        string GradeText = Intent.gradePct == 0.0 ? "flat"
            : Intent.gradePct > 0.0
                ? $"up {Fmt(Intent.gradePct, "0")}%"
                : $"down {Fmt(Math.Abs(Intent.gradePct), "0")}%";
        string HeadDoing = Intent.Asleep ? "asleep" : Intent.DoingLabel;
        string AskedText = Intent.AskedPaceMps > 0.0 && !Intent.Asleep
            ? $" — you asked for {Fmt(AskedKmh, "0.#")} km/h" : "";
        Out.AppendLine(
            $"{PlainWords.LabelHours(Clock.HourOfDay)}, {DayLabel} — " +
            $"{HeadDoing}, {LoadText}, {Intent.Surface}, {GradeText}{AskedText}");

        string PaceText;
        if (Intent.Asleep || Intent.AskedPaceMps <= 0.0)
            PaceText = "standing still";
        else
        {
            double CreditedKmh = _prevCreditedPaceKmh;
            if (Body.Glycogen.OutOfFuel)
                PaceText = $"{Fmt(CreditedKmh, "0.0")} km/h — out of fuel, " +
                    "a slow walk";
            else if (Intent.CarryOn)
            {
                double CarryCapKmh = Body.CarryPaceCapMps(
                    Intent.LoadKg, GradePct.Pct(Intent.gradePct),
                    terrainFraction(),
                    Clock.HourOfDay).Value * 3.6;
                PaceText = CreditedKmh < Intent.AskedPaceMps * 3.6 - 0.05
                    ? $"{Fmt(CreditedKmh, "0.0")} km/h — the carry act's own cap " +
                      $"holds it here — {Fmt(CarryCapKmh, "0.0")} km/h is the most " +
                      "the loaded carry can hold"
                    : $"{Fmt(CreditedKmh, "0.0")} km/h (uncapped)";
            }
            else if (CappedCount() > 0)
            {
                double SustainableKmh = BodyState.SustainablePaceMps(
                    Intent.LoadKg, GradePct.Pct(Intent.gradePct),
                    Body.EimdPct,
                    terrainFraction(), Body.WattsAtReserve(
                        GroupKind.Legs, Clock.HourOfDay),
                    GroupKind.Legs).Value * 3.6;
                PaceText = $"{Fmt(CreditedKmh, "0.0")} km/h — the cap is " +
                    $"holding it here ({Fmt(SustainableKmh, "0.0")} km/h is the most " +
                    "your legs can hold)";
            }
            else
            {
                PaceText = $"{Fmt(CreditedKmh, "0.0")} km/h (uncapped)";
            }
        }
        Out.AppendLine(LeftRight($"  pace    {PaceText}",
            $"walked so far {Fmt(DistanceKmTotal, "0.0")} km"));
        string FedText = !Intent.FedOn ? "starving"
            : Intent.FedFraction < 0.999 ? $"eating {Fmt(Intent.FedFraction, "0.##")} of what you burn"
            : "fed";
        Out.AppendLine(LeftRight(
            $"  fuel    glycogen {Fmt(Body.GlycogenStorePct.Value, "0.0")}% — {FedText}",
            $"the legs can refill to " +
            $"{Fmt(Body.CeilingPct(GroupKind.Legs).Value, "0.0")}% at most " +
            $"(out of fuel at {Fmt(Energy.OutOfFuelFloorPct.Value, "0")}%)"));
        string DamageText = Body.EimdPct.Value > 0.05
            ? $"muscle damage {Fmt(Body.EimdPct.Value, "0.0")}% — " +
              $"{PlainWords.Soreness(Body.EimdPct)}"
            : "none — eimd 0%";
        Out.AppendLine(LeftRight($"  damage  {DamageText}",
            Body.FeltLineOf(GroupKind.Legs)));

        Out.AppendLine();
        Out.AppendLine("  group   tank    W of limit     usable   strength   note");
        foreach (MuscleGroup Group in Body.Groups)
        {
            string Name = Group.Kind.ToString().ToLowerInvariant();
            Out.AppendLine(
                $"  {Name,-5}   {Group.ReservePct.Value,3:0}%    " +
                $"{_lastTickWatts[(int)Group.Kind],5:0} / " +
                $"{Energy.GroupLimitWatts[Group.Kind].Value,5:0} W   " +
                $"{Body.UsableReservePct(Group.Kind).Value,3:0}%    " +
                $"{Group.StrengthPct.Value,5:0}%    " +
                Body.FeltLineOf(Group.Kind));
        }

        Out.AppendLine();
        Out.AppendLine($"  flags   {FlagsText()}");
        Out.AppendLine($"  body    {PlainWords.Capability(Body)}");
        return Out.ToString().TrimEnd();
    }

    private static string LeftRight(string Left, string Right)
        => Left.PadRight(44) + Right;

    private TerrainFraction terrainFraction()
        => Energy.Surfaces.TryGetValue(Intent.Surface, out var Surface)
            ? Surface.TerrainFrac : TerrainFraction.Fraction(1.0);

    /// <summary>The flags line: which groups are exhausted, whether a pace cap
    /// is held, and whether the cross-group penalty is on, with what it leaves
    /// and how long is left.</summary>
    private string FlagsText()
    {
        var Parts = new List<string>();
        var Exhausted = BodyState.AllGroups.Where(Body.ExhaustedOf)
            .Select(g => g.ToString().ToLowerInvariant()).ToList();
        if (Exhausted.Count > 0)
            Parts.Add($"{string.Join(", ", Exhausted)} exhausted");
        var Held = BodyState.AllGroups.Where(Body.PaceCapHeldOf)
            .Select(g => g.ToString().ToLowerInvariant()).ToList();
        if (Held.Count > 0)
            Parts.Add($"held pace cap on ({string.Join(", ", Held)})");
        var Sources = BodyState.AllGroups.Where(Body.IsDrainedSource).ToList();
        var Others = BodyState.AllGroups.Where(g => !Body.IsDrainedSource(g))
            .ToList();
        if (Sources.Count > 0 && Others.Count > 0)
        {
            double ReservePct = Body.ReservePctOf(Others[0]).Value;
            double UsableFrac = ReservePct > 0.0
                ? Body.UsableReservePct(Others[0]).Value / ReservePct : 1.0;
            string OthersNames = string.Join(" and ",
                Others.Select(g => g.ToString().ToLowerInvariant()));
            // The countdown rides on the drained source's own timer.
            double TimerMin = BodyState.AllGroups
                .Where(Body.IsDrainedSource)
                .Max(Body.CouplingTimerMinOf).Value;
            Parts.Add("cross-group penalty on the " +
                $"{OthersNames} " +
                $"(usable {Fmt(UsableFrac * 100.0, "0")}% of tank), " +
                $"{(int)Math.Round(TimerMin)} min left");
        }
        else if (Sources.Count > 0)
        {
            Parts.Add("cross-group penalty on — every group is drained");
        }
        if (Parts.Count == 0)
            return "none — nothing is limiting you, " +
                "no cross-group penalty";
        return string.Join("; ", Parts);
    }

    /// <summary>The march could-query: what the body can still hold at an
    /// asked march pace, in plain words.</summary>
    public string CanMarchKmh(double Kmh)
    {
        SpeedMps SpeedMps = SpeedMps.Create(Meter.Create(Kmh / 3.6), Second.Create(1.0));
        SpeedMps SustainableMps = BodyState.SustainablePaceMps(Intent.LoadKg,
            GradePct.Pct(Intent.gradePct), Body.EimdPct, terrainFraction(),
            Body.WattsAtReserve(GroupKind.Legs, Clock.HourOfDay),
            GroupKind.Legs);
        var Out = new System.Text.StringBuilder();
        if (Intent.PackKg > 0.0
            && Body.IsRefusedForForce(ActKind.LoadedMarch))
            Out.AppendLine(
                "the legs are not strong enough yet for the loaded march — " +
                "they cannot pay its demand.");
        if (SpeedMps.Value <= SustainableMps.Value + 1e-9)
        {
            Out.Append(
                $"march {Fmt(Kmh, "0.#")} km/h now: yes — " +
                $"{Fmt(SustainableMps.Value * 3.6, "0.0")} km/h is the most your legs can hold.");
            double SurplusWatts = BodyState.SplitWatts(
                Gait.UsedW(Intent.LoadKg, SpeedMps,
                    GradePct.Pct(Intent.gradePct),
                    Body.EimdPct, terrainFraction()), ActClass.Locomotion)[0].Value
                - Body.WattsAtReserve(GroupKind.Legs, Clock.HourOfDay).Value;
            if (SurplusWatts > 0.0)
            {
                double TankJoules = Energy.TankJ[GroupKind.Legs].Value
                    * Body.UsableReservePct(GroupKind.Legs).Value / 100.0;
                double Minutes = TankJoules / SurplusWatts / 60.0;
                Out.Append(
                    $" At that pace the legs' tank runs to the " +
                    $"{Energy.ExhaustionEntryPct.Value:0}% empty mark in " +
                    $"{Fmt(Minutes, "0")} min.");
            }
            else
            {
                Out.Append(" At that pace the legs sit under their limit — " +
                    "the tank holds.");
            }
        }
        else
        {
            Out.Append(
                $"march {Fmt(Kmh, "0.#")} km/h now: no — " +
                $"{Fmt(SustainableMps.Value * 3.6, "0.0")} km/h is the most your " +
                "legs can hold.");
        }
        return Out.ToString();
    }
    /// <summary>The carry could-query: the heaviest one-hand mass the body can still hold, in plain words.</summary>
    public string CanCarry()
    {
        LoadKg HeaviestKg = Body.HeaviestOneHandCarryKg;
        bool Refused = Body.IsRefusedForForce(ActKind.OneHandCarry);
        return Refused
            ? $"the arms are not strong enough yet for the one-hand carry; " +
              $"they can hold about {Fmt(HeaviestKg.Value, "0")} kg."
            : $"you can still carry {Fmt(HeaviestKg.Value, "0")} kg in one hand.";
    }
    /// <summary>The jump could-query: whether the legs' tank can pay for a jump and keep going, in plain words.</summary>
    public string CanJump()
    {
        if (Body.ExhaustedOf(GroupKind.Legs))
            return "no jump — the legs are exhausted.";
        if (Body.Glycogen.OutOfFuel)
            return "no jump — out of fuel.";
        if (Body.UsableReservePct(GroupKind.Legs).Value - Energy.JumpDrainPct.Value
            <= Energy.ExhaustionEntryPct.Value)
            return "no jump — the jump would take the legs' usable reserve " +
                $"past the {Energy.ExhaustionEntryPct.Value:0}% floor.";
        return "the jump is available — 5% off the legs' tank.";
    }
}
