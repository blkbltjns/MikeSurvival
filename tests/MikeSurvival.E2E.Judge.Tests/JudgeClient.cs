using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The LLM judge: one OpenAI-compatible chat-completions call per
/// scenario, temperature 0, bearer auth. Transport errors — connection
/// failures, timeouts, a response stream breaking mid-read — and empty
/// replies — reasoning but no content — retry once; a substantive verdict,
/// including "not plausible", comes back as-is and is the test's
/// result.</summary>
public sealed class JudgeClient : IDisposable
{
    /// <summary>The watchdog, not part of what any test asserts: a hung judge
    /// call fails instead of hanging the suite. Generous enough for a real
    /// slow-but-working call — the diaries verdict is several thousand
    /// output tokens, and slow provider nights have run it past 180 s.</summary>
    public const int TimeoutMs = 480_000;

    /// <summary>The reply's completion budget: the verdict plus headroom.
    /// The verdict is small; the budget is never the binding limit.</summary>
    public const int MaxTokens = 16384;

    /// <summary>The reasoning parameter: the model's lowest effort tier above
    /// off. deepseek-v4-flash-0731 thinks by default at high effort, big
    /// enough to spend the whole completion budget before any content, and
    /// its ladder has three real tiers — low, high, max. Effort low through
    /// the unified reasoning parameter is the one shape the endpoint
    /// honors; the reply then carries content with headroom.</summary>
    public const string ReasoningEffort = "low";

    /// <summary>The serving provider the judges pin the endpoint to, by
    /// slug, with fallbacks off. OpenRouter load-balances the model across
    /// providers by price, and only some of them bind the reasoning
    /// effort — the others ignore it, the model runs at its default high
    /// effort, and the whole completion budget goes to thinking before any
    /// content.</summary>
    public const string ProviderSlug = "together";

    private readonly HttpClient _http;
    private readonly JudgeConfig _config;

    public JudgeClient(JudgeConfig config)
        : this(config, new SocketsHttpHandler()) { }

    /// <summary>The handler injection the request-shape and retry tests
    /// use; nothing here touches the network.</summary>
    internal JudgeClient(JudgeConfig config, HttpMessageHandler handler)
    {
        _config = config;
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(TimeoutMs),
        };
    }

    public static JudgeClient FromKeysFile() =>
        new(JudgeConfig.FromKeysFile());

    public void Dispose() => _http.Dispose();

    /// <summary>One physiology-plausibility judge call over the scenario
    /// description and the artifact text.</summary>
    public Task<IReadOnlyList<DayVerdict>> JudgeAsync(
        string scenarioDescription, string artifactText) =>
        JudgeCoreAsync(
            JudgePrompt.SystemPrompt,
            JudgePrompt.UserContent(scenarioDescription, artifactText),
            VerdictParser.Parse);

    /// <summary>One naive-reader judge call over the scenario and the
    /// felt-experience narrative — the same client, the same call shape,
    /// the naive reader's prompt and verdict schema.</summary>
    public Task<IReadOnlyList<FeelsRealVerdict>> JudgeFeelRealAsync(
        string scenarioDescription, string narrative) =>
        JudgeCoreAsync(
            JudgePrompt.NaiveReaderSystemPrompt,
            JudgePrompt.NaiveReaderUserContent(scenarioDescription, narrative),
            VerdictParser.ParseFeelReal);

    /// <summary>One call per scenario; one retry on transport errors
    /// only; the parse turns the reply into the caller's verdicts.</summary>
    private async Task<IReadOnlyList<T>> JudgeCoreAsync<T>(
        string systemPrompt, string userContent,
        Func<string, IReadOnlyList<T>> parse)
    {
        string reply;
        try
        {
            reply = await SendOnceAsync(systemPrompt, userContent);
        }
        catch (Exception e) when (IsTransportError(e) || IsEmptyReply(e))
        {
            reply = await SendOnceAsync(systemPrompt, userContent);
        }
        return parse(reply);
    }

    /// <summary>A connection failure, a timeout, or a response stream
    /// breaking mid-read — the only failures the call retries. HTTP status
    /// failures are the protocol's, not the transport's, and are not
    /// retried.</summary>
    internal static bool IsTransportError(Exception e) =>
        e is HttpRequestException
        || e is IOException
        || e is SocketException
        || (e is TaskCanceledException canceled
            && canceled.InnerException is TimeoutException);

    /// <summary>A reply that carried reasoning but no content — an empty
    /// verdict, not a substantive one. Retries once with the transport
    /// errors; a second one is the result.</summary>
    internal static bool IsEmptyReply(Exception e) =>
        e is JudgeProtocolException protocol && protocol.EmptyReply;

    internal string BuildChatCompletionsUrl() =>
        _config.BaseUrl.TrimEnd('/') + "/chat/completions";

    private async Task<string> SendOnceAsync(
        string systemPrompt, string userContent)
    {
        var payload = new
        {
            model = _config.Model,
            temperature = 0.0,
            max_tokens = MaxTokens,
            reasoning = new { effort = ReasoningEffort },
            provider = new
            {
                order = new[] { ProviderSlug },
                allow_fallbacks = false,
            },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent },
            },
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Post, BuildChatCompletionsUrl());
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", _config.ApiKey);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload), Encoding.UTF8,
            "application/json");
        HttpResponseMessage? response = null;
        try
        {
            try
            {
                response = await _http.SendAsync(request);
            }
            catch (TaskCanceledException e)
                when (e.InnerException is TimeoutException)
            {
                throw new HttpRequestException(
                    $"The judge call timed out after {TimeoutMs / 1000} s.", e);
            }
            string body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new JudgeProtocolException(
                    $"Judge HTTP {(int)response.StatusCode}: " +
                    VerdictParser.TruncateForError(body));
            return ExtractReplyContent(body);
        }
        finally
        {
            response?.Dispose();
        }
    }

    /// <summary>The reply text the judge wrote, out of the chat-completions
    /// envelope. A reply that carries reasoning but no content — a reasoning
    /// model that spent its budget thinking — is a plain error naming
    /// exactly that.</summary>
    private static string ExtractReplyContent(string body)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException e)
        {
            throw new JudgeProtocolException(
                "Judge HTTP reply is not JSON (" + e.Message + "). Reply: " +
                VerdictParser.TruncateForError(body));
        }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
                throw new JudgeProtocolException(
                    "Judge reply holds no choices. Reply: " +
                    VerdictParser.TruncateForError(body));
            JsonElement choice = choices[0];
            if (!choice.TryGetProperty("message", out var messageEl))
                throw new JudgeProtocolException(
                    "Judge reply holds no message. Reply: " +
                    VerdictParser.TruncateForError(body));
            if (HoldsReasoningButNoContent(messageEl))
                throw new JudgeProtocolException(
                    "The judge model returned reasoning but no content" +
                    BuildFinishNote(doc.RootElement, choice) + ".",
                    emptyReply: true);
            if (!messageEl.TryGetProperty("content", out var contentEl)
                || contentEl.ValueKind != JsonValueKind.String
                || contentEl.GetString() is not { Length: > 0 } content)
                throw new JudgeProtocolException(
                    "Judge reply holds no message content" +
                    BuildFinishNote(doc.RootElement, choice) + ". Reply: " +
                    VerdictParser.TruncateForError(body));
            return content;
        }
    }

    /// <summary>The finish reason and the token usage, for errors that
    /// name a truncated, starved, or empty reply: whether the reply hit
    /// the completion budget and how much of it went to reasoning.</summary>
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
                note += $", completion_tokens: {completion.GetInt32()}";
            if (usage.TryGetProperty("completion_tokens_details", out var details)
                && details.ValueKind == JsonValueKind.Object
                && details.TryGetProperty("reasoning_tokens", out var reasoning)
                && reasoning.ValueKind == JsonValueKind.Number)
                note += $", reasoning_tokens: {reasoning.GetInt32()}";
        }
        return note + ")";
    }

    /// <summary>Content is missing or empty while the reply carries
    /// reasoning instead — whether as a string or as the details array some
    /// providers populate.</summary>
    private static bool HoldsReasoningButNoContent(JsonElement message)
    {        if (message.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.String
            && content.GetString()!.Length > 0)
            return false;
        if (message.TryGetProperty("reasoning", out var reasoning)
            && reasoning.ValueKind == JsonValueKind.String
            && reasoning.GetString()!.Length > 0)
            return true;
        if (message.TryGetProperty("reasoning_details", out var details)
            && (details.ValueKind == JsonValueKind.String
                && details.GetString()!.Length > 0
                || details.ValueKind == JsonValueKind.Array
                && details.GetArrayLength() > 0))
            return true;
        return false;
    }
}
