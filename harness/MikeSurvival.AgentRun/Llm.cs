using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using MikeSurvival.Shared;

namespace MikeSurvival.AgentRun;

/// <summary>OpenAI-compatible chat-completions client for OpenRouter:
/// temperature 0, low reasoning tier sent in both accepted fields. The API key
/// comes from the gitignored keys file and is never printed.</summary>
public sealed class Llm : IDisposable
{
    public const string Model = "deepseek/deepseek-v4-flash-0731";
    public const string BaseUrl = OpenRouterClientHelper.DefaultBaseUrl;
    public const int TimeoutMs = 300_000;

    private readonly HttpClient _http;
    private readonly string _apiKey;

    public Llm(string apiKey)
        : this(apiKey, new SocketsHttpHandler())
    {
    }

    internal Llm(string apiKey, HttpMessageHandler handler)
    {
        _apiKey = apiKey;
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(TimeoutMs),
        };
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The keys file's OPENROUTER_API_KEY field, found by walking
    /// up from the current directory only. Throws naming the file, never the
    /// value, when it is missing.</summary>
    public static string ApiKeyFromKeysFile()
        => OpenRouterClientHelper.FindApiKey(Directory.GetCurrentDirectory())
            ?? throw new InvalidOperationException(
                "No OPENROUTER_API_KEY found — create secrets/api-keys.env " +
                "with a line OPENROUTER_API_KEY=<your OpenRouter key>.");

    /// <summary>One completion: sends the system and user texts, returns the
    /// reply's content. Retries up to three sends on transient failures:
    /// transport errors (connection, I/O, socket, and timeout errors), HTTP 429
    /// and 5xx responses, and empty replies where content is missing or the
    /// reasoning budget consumed the completion. Non-retryable 4xx errors,
    /// invalid JSON, and malformed envelopes fail immediately.</summary>
    public async Task<string> CompleteAsync(string systemPrompt,
        string userContent)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await SendAsync(systemPrompt, userContent);
            }
            catch (Exception error) when (attempt < 3 && IsRetryable(error))
            {
                await Task.Delay(500 * attempt);
            }
        }
    }

    private static bool IsRetryable(Exception error)
    {
        if (error is HttpRequestException httpError && httpError.StatusCode is { } status)
            return status == HttpStatusCode.TooManyRequests || (int)status >= 500;
        if (error is LlmReplyException replyError)
            return replyError.IsRetryable;
        return error is HttpRequestException or IOException or SocketException or TaskCanceledException;
    }

    private async Task<string> SendAsync(string systemPrompt,
        string userContent)
    {
        using var request = OpenRouterClientHelper.BuildChatCompletionsRequest(
            BaseUrl, _apiKey, Model, OpenRouterClientHelper.DefaultMaxTokens,
            "low", systemPrompt, userContent);
        using HttpResponseMessage response = await _http.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode}: {OpenRouterClientHelper.Truncate(body)}",
                inner: null,
                statusCode: response.StatusCode);
        }

        if (OpenRouterClientHelper.TryExtractChatCompletionContent(
                body, out string text, out var failureKind, out string detail))
        {
            return text;
        }

        string snippet = OpenRouterClientHelper.Truncate(body);
        throw failureKind switch
        {
            ChatCompletionFailureKind.InvalidJson => new JsonException(detail),
            ChatCompletionFailureKind.NoChoices => new LlmReplyException(
                $"The model reply held no choices. Body: {snippet}", isRetryable: false),
            ChatCompletionFailureKind.NoMessage => new LlmReplyException(
                $"The model reply held no message. Body: {snippet}", isRetryable: false),
            ChatCompletionFailureKind.ReasoningButNoContent => new LlmReplyException(
                $"The model returned reasoning but no content{detail}. Body: {snippet}", isRetryable: true),
            _ => new LlmReplyException(
                $"The model returned no content{detail}. Body: {snippet}", isRetryable: true),
        };
    }

    private sealed class LlmReplyException : InvalidOperationException
    {
        public bool IsRetryable { get; }

        public LlmReplyException(string message, bool isRetryable)
            : base(message)
        {
            IsRetryable = isRetryable;
        }
    }
}
