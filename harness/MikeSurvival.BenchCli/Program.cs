using MikeSurvival.BenchCli;
using MikeSurvival.BodyBench;

// The body bench: a manual testing interface over the body simulation.
// No args — the REPL. `run <file>` — a headless script run. The command
// layer itself lives in src/MikeSurvival.BodyBench.

if (args.Length == 0)
{
    var Executor = new Executor();
    Executor.PlayHandler = Play =>
        PlayLoop.Run(Executor.Session, Play.Multiplier);
    Repl.Run(Executor);
    return 0;
}

if (args[0] == "run" && args.Length == 2)
{
    var Executor = new Executor();
    if (!File.Exists(args[1]))
    {
        Console.WriteLine($"no script at {args[1]}.");
        return 2;
    }
    Report Run = Executor.Execute($"run {args[1]}");
    foreach (string Line in Run.Lines) Console.WriteLine(Line);
    return Run.Error ? 1 : 0;
}

Console.WriteLine("usage: MikeSurvival.BenchCli          — the REPL");
Console.WriteLine("       MikeSurvival.BenchCli run <file>  — a headless script run");
return 2;
