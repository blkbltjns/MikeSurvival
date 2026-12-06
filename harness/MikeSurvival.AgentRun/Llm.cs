using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.AgentRun;

/// <summary>One OpenAI-compatible chat-completions client over the same
/// endpoint the judges use: temperature 0, the model's low reasoning tier
/// sent both ways the endpoint accepts. The API key comes from the
/// gitignored keys file and is never printed.</summary>
public sealed class Llm : IDisposable
{
    public const string Model = "deepseek/deepseek-v4-flash-0731";
    public const string BaseUrl = "https://openrouter.ai/api/v1";
    public const int TimeoutMs = 300_000;

    private readonly HttpClient _http = new()
    {
        Timeout = TimeSpan.FromMilliseconds(TimeoutMs),
    };
    private readonly string _apiKey;

    public Llm(string apiKey) => _apiKey = apiKey;

    public void Dispose() => _http.Dispose();

    /// <summary>The keys file's OPENROUTER_API_KEY field, found by walking
    /// up from the current directory. Throws naming the file, never the
    /// value, when it is missing.</summary>
    public static string ApiKeyFromKeysFile()
    {
        for (string? dir = Directory.GetCurrentDirectory();
             dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string path = Path.Combine(dir, "secrets", "api-keys.env");
            if (!File.Exists(path))
                continue;
            foreach (string line in File.ReadAllText(path)
                         .Replace("\r\n", "\n").Split('\n'))
            {
                string entry = line.Trim();
                int equals = entry.IndexOf('=');
                if (equals > 0 && entry[..equals].Trim()
                    == "OPENROUTER_API_KEY")
                {
                    string value = entry[(equals + 1)..].Trim()
                        .Trim('"', '\'');
                    if (value.Length > 0)
                        return value;
                }
            }
        }
        throw new InvalidOperationException(
            "No OPENROUTER_API_KEY found — create secrets/api-keys.env " +
            "with a line OPENROUTER_API_KEY=<your OpenRouter key>.");
    }

    /// <summary>One completion: sends the system and user texts, returns the
    /// reply's content. Retries up to three sends on the failures that are
    /// the endpoint's, not the answer's: transport errors — connection
    /// failures and the client's own timeouts — and empty replies, the
    /// reasoning budget burning the whole completion and returning no
    /// content. HTTP failures with a body, and replies that parse, come
    /// back as-is.</summary>
    public async Task<string> CompleteAsync(string systemPrompt,
        string userContent)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await SendAsync(systemPrompt, userContent);
            }
            catch (Exception error) when (attempt < 3
                && error is (HttpRequestException or TaskCanceledException
                    or InvalidOperationException))
            {
            }
        }
    }

    private async Task<string> SendAsync(string systemPrompt,
        string userContent)
    {
        object Payload() => new
        {
            model = Model,
            temperature = 0.0,
            max_tokens = 32768,
            reasoning = new { effort = "low" },
            reasoning_effort = "low",
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent },
            },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post,
            BaseUrl + "/chat/completions");
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _apiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(Payload()), Encoding.UTF8,
            "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode}: {Truncate(body)}");
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("choices", out var choices)
            || choices.GetArrayLength() == 0
            || !choices[0].TryGetProperty("message", out var message)
            || !message.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.String
            || content.GetString() is not { Length: > 0 } text)
            throw new InvalidOperationException(
                "The model returned no content. Body: " + Truncate(body));
        return text;
    }

    private static string Truncate(string text)
        => text.Length <= 400 ? text : text[..400] + "…";
}
