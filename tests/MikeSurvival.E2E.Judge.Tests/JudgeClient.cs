using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The LLM judge: one OpenAI-compatible chat-completions call per
/// scenario, temperature 0, bearer auth. Transport errors — connection
/// failures, timeouts, a response stream breaking mid-read — retry once; a
/// substantive verdict, including "not plausible", comes back as-is and is
/// the test's result.</summary>
public sealed class JudgeClient : IDisposable
{
    public const int TimeoutMs = 180_000;

    /// <summary>The reply's completion budget: the verdict and the
    /// reasoning the model may spend first. 4000 starved content entirely
    /// on a reasoning model; 16384 covers both.</summary>
    public const int MaxTokens = 16384;

    /// <summary>The reasoning bound, not a switch: the endpoint mandates
    /// reasoning and rejects disabling it, and unbounded reasoning runs a
    /// judged call for minutes.</summary>
    public const int ReasoningMaxTokens = 1024;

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

    public static JudgeClient FromEnvironment() =>
        new(JudgeConfig.FromEnvironment());

    public void Dispose() => _http.Dispose();

    /// <summary>One physiology-plausibility judge call over the scenario
    /// description and the artifact text.</summary>
    public Task<IReadOnlyList<DayVerdict>> JudgeAsync(
        string scenarioDescription, string artifactText) =>
        JudgeCoreAsync(
            JudgePrompt.SystemPrompt,
            JudgePrompt.UserContent(scenarioDescription, artifactText),
            VerdictParser.Parse);

    /// <summary>One smell-test judge call over the scenario and the
    /// felt-experience narrative — the same client, the same call shape,
    /// the naive reader's prompt and verdict schema.</summary>
    public Task<IReadOnlyList<SmellVerdict>> JudgeSmellAsync(
        string scenarioDescription, string narrative) =>
        JudgeCoreAsync(
            JudgePrompt.SmellSystemPrompt,
            JudgePrompt.SmellUserContent(scenarioDescription, narrative),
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
        catch (Exception e) when (IsTransportError(e))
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

    internal string ChatCompletionsUrl() =>
        _config.BaseUrl.TrimEnd('/') + "/chat/completions";

    private async Task<string> SendOnceAsync(
        string systemPrompt, string userContent)
    {
        var payload = new
        {
            model = _config.Model,
            temperature = 0.0,
            max_tokens = MaxTokens,
            reasoning = new { max_tokens = ReasoningMaxTokens },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent },
            },
        };
        using var request = new HttpRequestMessage(
            HttpMethod.Post, ChatCompletionsUrl());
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
                    VerdictParser.Snippet(body));
            return ChatReplyContent(body);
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
    private static string ChatReplyContent(string body)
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
                VerdictParser.Snippet(body));
        }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("choices", out var choices)
                || choices.ValueKind != JsonValueKind.Array
                || choices.GetArrayLength() == 0)
                throw new JudgeProtocolException(
                    "Judge reply holds no choices. Reply: " +
                    VerdictParser.Snippet(body));
            JsonElement choice = choices[0];
            if (!choice.TryGetProperty("message", out var messageEl))
                throw new JudgeProtocolException(
                    "Judge reply holds no message. Reply: " +
                    VerdictParser.Snippet(body));
            if (HoldsReasoningButNoContent(messageEl))
                throw new JudgeProtocolException(
                    "The judge model returned reasoning but no content.");
            if (!messageEl.TryGetProperty("content", out var contentEl)
                || contentEl.ValueKind != JsonValueKind.String
                || contentEl.GetString() is not { Length: > 0 } content)
                throw new JudgeProtocolException(
                    "Judge reply holds no message content. Reply: " +
                    VerdictParser.Snippet(body));
            return content;
        }
    }

    /// <summary>Content is missing or empty while the reply carries
    /// reasoning instead — whether as a string or as the details array some
    /// providers populate.</summary>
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
            && (details.ValueKind == JsonValueKind.String
                && details.GetString()!.Length > 0
                || details.ValueKind == JsonValueKind.Array
                && details.GetArrayLength() > 0))
            return true;
        return false;
    }
}
