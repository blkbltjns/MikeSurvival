namespace MikeSurvival.BodyBench;

/// <summary>A .bench script: exactly REPL syntax, one command per line, with
/// # comments and an optional title.</summary>
public sealed record BenchScript(string? Title, List<string> Commands);

/// <summary>Reads and writes .bench files. A script is the REPL's own command
/// text: what you type by hand is what the file holds, so a session's history
/// saves as a script and a script runs as a session.</summary>
public static class ScriptFile
{
    /// <summary>Reads a script. Blank lines and # comments are skipped; the
    /// first "# title:" comment becomes the script's title.</summary>
    public static BenchScript Load(string Path)
    {
        string? Title = null;
        var Commands = new List<string>();
        foreach (string Raw in System.IO.File.ReadAllLines(Path))
        {
            string Line = Raw.Trim();
            if (Line.Length == 0) continue;
            if (Line.StartsWith("#", StringComparison.Ordinal))
            {
                string Comment = Line[1..].Trim();
                if (Comment.StartsWith("title:", StringComparison.Ordinal))
                    Title = Comment["title:".Length..].Trim();
                continue;
            }
            Commands.Add(Line);
        }
        return new BenchScript(Title, Commands);
    }

    /// <summary>Writes a script: the title as a comment, then the commands.</summary>
    public static void Save(string Path, string? Title,
        IEnumerable<string> Commands)
    {
        var Out = new System.Text.StringBuilder();
        if (!string.IsNullOrEmpty(Title))
            Out.AppendLine($"# title: {Title}");
        foreach (string Command in Commands)
            Out.AppendLine(Command);
        System.IO.File.WriteAllText(Path, Out.ToString());
    }
}
