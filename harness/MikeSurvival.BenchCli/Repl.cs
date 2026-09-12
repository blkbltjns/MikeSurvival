using MikeSurvival.BodyBench;

namespace MikeSurvival.BenchCli;

/// <summary>The read-eval-print loop: prompt, read, execute, print. The
/// prompt carries a letter once sessions multiply — body> for the one
/// session, body(a)> for the active one among many.</summary>
public static class Repl
{
    public static void Run(Executor Executor)
    {
        Console.WriteLine("body bench — drive, perturb, inspect, compare.");
        Console.WriteLine("\"help\" lists the commands; \"quit\" leaves.");
        while (true)
        {
            Console.Write(Prompt(Executor));
            string? Line = Console.ReadLine();
            if (Line is null) break;                       // EOF: piped input ends
            Report Run = Executor.Execute(Line);
            foreach (string Text in Run.Lines) Console.WriteLine(Text);
            if (Run.Quit) break;
        }
    }

    /// <summary>The prompt: the active session's letter when sessions multiply.</summary>
    public static string Prompt(Executor Executor)
        => Executor.Sessions.Count > 1
            ? $"body({Executor.ActiveName})> "
            : "body> ";
}
