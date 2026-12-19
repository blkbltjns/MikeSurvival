using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.Shared;

internal enum ChatCompletionFailureKind
{
    None,
    InvalidJson,
    NoChoices,
    NoMessage,
    ReasoningButNoContent,
    NoContent,
}

/// <summary>OpenRouter keys-file discovery, request construction, and
/// chat-completions envelope parsing for <c>MikeSurvival.AgentRun</c>.
/// Callers supply their own directory search order and retry policy.</summary>
internal static class OpenRouterClientHelper
{
    public const string KeysDirName = "secrets";
    public const string KeysFileName = "api-keys.env";
    public const string ApiKeyField = "OPENROUTER_API_KEY";
    public const string DefaultBaseUrl = "https://openrouter.ai/api/v1";
    public const int DefaultMaxTokens = 32768;

    /// <summary>Parses `NAME=value` lines, skipping blanks and `#` comments,
    /// with surrounding whitespace and one optional matching pair of quotes
    /// stripped from values.</summary>
    public static IReadOnlyDictionary<string, string> ParseKeys(string keysFileText)
    {
        var fields = new Dictionary<string, string>();
        foreach (string line in keysFileText.Replace("\r\n", "\n").Split('\n'))
        {
            string entry = line.Trim();
            if (entry.Length == 0 || entry.StartsWith('#'))
                continue;
            int equals = entry.IndexOf('=');
            if (equals <= 0)
                continue;
            string value = entry[(equals + 1)..].Trim();
            if (value.Length >= 2
                && ((value[0] == '"' && value[^1] == '"')
                    || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }
            fields[entry[..equals].Trim()] = value;
        }
        return fields;
    }

    /// <summary>Walks up from <paramref name="startDirectories"/> in order and
    /// returns the first non-whitespace <c>OPENROUTER_API_KEY</c> value found,
    /// or null when absent.</summary>
    public static string? FindApiKey(params string[] startDirectories)
    {
        foreach (string path in EnumerateKeysFilePaths(startDirectories))
        {
            IReadOnlyDictionary<string, string> fields = ParseKeys(File.ReadAllText(path));
            if (fields.TryGetValue(ApiKeyField, out string? value)
                && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }
        return null;
    }

    private static IEnumerable<string> EnumerateKeysFilePaths(string[] startDirectories)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string root in startDirectories)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            string? dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            while (!string.IsNullOrEmpty(dir))
            {
                if (visited.Add(dir))
                {
                    string path = Path.Combine(dir, KeysDirName, KeysFileName);
                    if (File.Exists(path))
                        yield return path;
                }
                string? parent = Path.GetDirectoryName(dir);
                if (parent == dir)
                    break;
                dir = parent;
            }
        }
    }

    public static string BuildChatCompletionsUrl(string baseUrl) =>
        baseUrl.TrimEnd('/') + "/chat/completions";

    public static HttpRequestMessage BuildChatCompletionsRequest(
        string baseUrl,
        string apiKey,
        string model,
        int maxTokens,
        string reasoningEffort,
        string systemPrompt,
        string userContent)
    {
        var payload = new
        {
            model,
            temperature = 0.0,
            max_tokens = maxTokens,
            reasoning = new { effort = reasoningEffort },
            reasoning_effort = reasoningEffort,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent },
            },
        };
        var request = new HttpRequestMessage(
            HttpMethod.Post, BuildChatCompletionsUrl(baseUrl));
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        return request;
    }

    public static bool TryExtractChatCompletionContent(
        string body,
        out string content,
        out ChatCompletionFailureKind failureKind,
        out string detail)
    {
        content = "";
        detail = "";

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException e)
        {
            failureKind = ChatCompletionFailureKind.InvalidJson;
            detail = e.Message;
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
            {
                failureKind = ChatCompletionFailureKind.NoChoices;
                return false;
            }

            JsonElement choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object
                || !choice.TryGetProperty("message", out var messageEl)
                || messageEl.ValueKind != JsonValueKind.Object)
            {
                failureKind = ChatCompletionFailureKind.NoMessage;
                return false;
            }

            if (HoldsReasoningButNoContent(messageEl))
            {
                failureKind = ChatCompletionFailureKind.ReasoningButNoContent;
                detail = BuildFinishNote(doc.RootElement, choice);
                return false;
            }

            if (!messageEl.TryGetProperty("content", out var contentEl)
                || contentEl.ValueKind != JsonValueKind.String
                || contentEl.GetString() is not { Length: > 0 } text)
            {
                failureKind = ChatCompletionFailureKind.NoContent;
                detail = BuildFinishNote(doc.RootElement, choice);
                return false;
            }

            content = text;
            failureKind = ChatCompletionFailureKind.None;
            return true;
        }
    }

    /// <summary>The finish reason and token usage, for errors that name a
    /// truncated, starved, or empty reply.</summary>
    private static string BuildFinishNote(JsonElement root, JsonElement choice)
    {
        string finish = choice.TryGetProperty("finish_reason", out var f)
            && f.ValueKind == JsonValueKind.String
            ? f.GetString() ?? "unknown"
            : "unknown";
        string note = $" (finish_reason: {finish}";
        if (root.TryGetProperty("usage", out var usage)
            && usage.ValueKind == JsonValueKind.Object)
        {
            if (usage.TryGetProperty("completion_tokens", out var completion)
                && completion.ValueKind == JsonValueKind.Number)
                note += $", completion_tokens: {FormatTokenCount(completion)}";
            if (usage.TryGetProperty("completion_tokens_details", out var details)
                && details.ValueKind == JsonValueKind.Object
                && details.TryGetProperty("reasoning_tokens", out var reasoning)
                && reasoning.ValueKind == JsonValueKind.Number)
                note += $", reasoning_tokens: {FormatTokenCount(reasoning)}";
        }
        return note + ")";
    }

    private static string FormatTokenCount(JsonElement tokenElement)
        => tokenElement.TryGetInt64(out long count)
            ? count.ToString(CultureInfo.InvariantCulture)
            : tokenElement.GetRawText();

    /// <summary>True when content is missing or empty while the reply carries
    /// reasoning instead — whether as a string or as a details array.</summary>
    private static bool HoldsReasoningButNoContent(JsonElement message)
    {
        if (message.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.String
            && content.GetString()!.Length > 0)
            return false;
        if (message.TryGetProperty("reasoning", out var reasoning)
            && reasoning.ValueKind == JsonValueKind.String
            && reasoning.GetString()!.Length > 0)
            return true;
        if (message.TryGetProperty("reasoning_details", out var details)
            && ((details.ValueKind == JsonValueKind.String
                    && details.GetString()!.Length > 0)
                || (details.ValueKind == JsonValueKind.Array
                    && details.GetArrayLength() > 0)))
            return true;
        return false;
    }

    public static string Truncate(string text, int maxLength = 400)
    {
        int clampedLength = Math.Max(0, maxLength);
        return text.Length <= clampedLength ? text : text[..clampedLength] + "…";
    }
}
