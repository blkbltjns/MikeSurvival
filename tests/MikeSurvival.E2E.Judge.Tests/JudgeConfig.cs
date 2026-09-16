namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The judge endpoint configuration. The endpoint and model are
/// fixed in code; the API key is read from the gitignored keys file,
/// checked for presence, and sent as bearer auth — it is never printed.</summary>
public sealed record JudgeConfig(string BaseUrl, string ApiKey, string Model)
{
    /// <summary>The gitignored directory holding the keys file.</summary>
    public const string KeysDirName = "secrets";

    /// <summary>The keys file the judges read; the API key lives there, not
    /// in the environment.</summary>
    public const string KeysFileName = "api-keys.env";

    /// <summary>The keys-file field holding the OpenRouter API key.</summary>
    public const string ApiKeyField = "OPENROUTER_API_KEY";

    /// <summary>The OpenAI-compatible endpoint root the judges call.</summary>
    public const string DefaultBaseUrl = "https://openrouter.ai/api/v1";

    /// <summary>The model behind both judges.</summary>
    public const string JudgeModel = "deepseek/deepseek-v4-flash-0731";

    /// <summary>The keys file's repo-relative path, as the skip messages
    /// name it.</summary>
    public static string KeysFilePath => $"{KeysDirName}/{KeysFileName}";

    /// <summary>The keys file's fields: `NAME=value` lines, `#` comments
    /// and blanks skipped, a value everything after the first `=` with
    /// surrounding blanks and one optional pair of quotes stripped.</summary>
    public static IReadOnlyDictionary<string, string> ParseKeys(
        string keysFileText)
    {
        var fields = new Dictionary<string, string>();
        foreach (string line in keysFileText.Replace("\r\n", "\n").Split('\n'))
        {
            string entry = line.Trim();
            if (entry.Length == 0 || entry.StartsWith('#')) continue;
            int equals = entry.IndexOf('=');
            if (equals <= 0) continue;
            string value = entry[(equals + 1)..].Trim();
            if (value.Length >= 2
                && (value[0] == '"' && value[^1] == '"'
                    || value[0] == '\'' && value[^1] == '\''))
                value = value[1..^1];
            fields[entry[..equals].Trim()] = value;
        }
        return fields;
    }

    /// <summary>The keys-file fields that are absent or blank — empty when
    /// the file holds a usable key. Only presence is checked; no value is
    /// read out.</summary>
    public static IReadOnlyList<string> FindMissingKeyFields(
        IReadOnlyDictionary<string, string> fields) =>
        fields.TryGetValue(ApiKeyField, out string? key)
            && !string.IsNullOrWhiteSpace(key)
            ? []
            : [ApiKeyField];

    /// <summary>The one-line instruction the judged tests print when they
    /// skip: which field to set, where — the name only, never a value.</summary>
    public static string BuildSkipMessage(IReadOnlyList<string> missingFields) =>
        "LLM judge skipped — set " + string.Join(", ", missingFields)
        + $" in {KeysFilePath}.";

    /// <summary>The one-line instruction when the keys file itself is
    /// absent.</summary>
    public static string BuildFileMissingMessage =>
        $"LLM judge skipped — create {KeysFilePath} with a line " +
        $"{ApiKeyField}=<your OpenRouter key>.";

    /// <summary>The reason the judge cannot run — null when the keys file
    /// exists and holds a usable key field.</summary>
    public static string? FindMissingReason(string? keysFileText)
    {
        if (keysFileText is null)
            return BuildFileMissingMessage;
        IReadOnlyList<string> missing =
            FindMissingKeyFields(ParseKeys(keysFileText));
        return missing.Count > 0 ? BuildSkipMessage(missing) : null;
    }

    /// <summary>Builds the config from the keys file's text. Throws when
    /// the key field is missing or blank, naming the field and the file,
    /// never the value.</summary>
    public static JudgeConfig FromKeysText(string keysFileText)
    {
        IReadOnlyDictionary<string, string> fields = ParseKeys(keysFileText);
        if (FindMissingKeyFields(fields).Count > 0)
            throw new InvalidOperationException(BuildSkipMessage([ApiKeyField]));
        return new JudgeConfig(
            DefaultBaseUrl, fields[ApiKeyField], JudgeModel);
    }

    /// <summary>The keys file's text — the nearest `secrets/api-keys.env`
    /// walking up from the test host's base directory and the process's
    /// current directory — null when neither path reaches one. Walking up
    /// keeps `dotnet test` working from any depth.</summary>
    public static string? FindKeysFileText()
    {
        foreach (string root in new[]
                 {
                     AppContext.BaseDirectory, Environment.CurrentDirectory
                 })
            for (string? dir = root; dir is not null;
                 dir = Path.GetDirectoryName(dir))
            {
                string path = Path.Combine(dir, KeysDirName, KeysFileName);
                if (File.Exists(path))
                    return File.ReadAllText(path);
            }
        return null;
    }

    /// <summary>Reads the keys file and builds the config from it. Throws
    /// when the file is missing or the key field is blank, naming the file
    /// and the field, never the value.</summary>
    public static JudgeConfig FromKeysFile()
    {
        string? text = FindKeysFileText();
        if (text is null)
            throw new InvalidOperationException(BuildFileMissingMessage);
        return FromKeysText(text);
    }
}