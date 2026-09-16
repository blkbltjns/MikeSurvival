using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The judge call's request shape, asserted against a stub
/// handler — no network, no credentials.</summary>
public sealed class JudgeClientTests
{
    private const string StubReply = """
        {
          "choices": [
            {
              "index": 0,
              "message": { "role": "assistant",
                "content": "[{\"day\": \"Day 1 — Hill Walk\", \"plausible\": true, \"implausibleElements\": [], \"notes\": \"none\"}]" },
              "finish_reason": "stop"
            }
          ]
        }
        """;

    [Fact]
    public async Task Judge_call_posts_openai_chat_completions_shape()
    {
        var handler = new StubHandler();
        var config = new JudgeConfig(
            "https://api.example.test/v1/", "stub-key", "stub-model");
        using var client = new JudgeClient(config, handler);

        var verdicts = await client.JudgeAsync("scenario text", "artifact text");

        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("https://api.example.test/v1/chat/completions",
            request.Uri);
        Assert.Equal("Bearer", request.AuthScheme);
        Assert.Equal("stub-key", request.AuthParameter);
        using var json = JsonDocument.Parse(request.Body);
        var root = json.RootElement;
        Assert.Equal("stub-model", root.GetProperty("model").GetString());
        Assert.Equal(0.0, root.GetProperty("temperature").GetDouble());
        Assert.Equal(JudgeClient.MaxTokens,
            root.GetProperty("max_tokens").GetInt32());
        // The lowest effort tier above off: thinking on, on the smallest
        // budget the tiers offer.
        Assert.Equal(JudgeClient.ReasoningEffort,
            root.GetProperty("reasoning").GetProperty("effort")
                .GetString());
        var provider = root.GetProperty("provider");
        Assert.Equal(JudgeClient.ProviderSlug,
            provider.GetProperty("order")[0].GetString());
        Assert.False(provider.GetProperty("allow_fallbacks").GetBoolean());
        var messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Contains("physiologist",
            messages[0].GetProperty("content").GetString());
        Assert.Contains("implausibleElements",
            messages[0].GetProperty("content").GetString());
        Assert.Contains("scenario text",
            messages[1].GetProperty("content").GetString());
        Assert.Contains("artifact text",
            messages[1].GetProperty("content").GetString());
        var day = Assert.Single(verdicts);
        Assert.True(day.Plausible);
        Assert.Equal("Day 1 — Hill Walk", day.Day);
        Assert.Empty(day.ImplausibleElements);
        Assert.Equal("none", day.Notes);
    }

    [Fact]
    public async Task Transport_error_retries_once_then_succeeds()
    {
        var handler = new StubHandler();
        handler.Respond = attempt => attempt == 0
            ? throw new HttpRequestException("connection refused")
            : Ok(StubReply);
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        var verdicts = await client.JudgeAsync("scenario", "artifact");

        Assert.Equal(2, handler.Attempts);
        Assert.True(Assert.Single(verdicts).Plausible);
    }

    [Fact]
    public async Task Transport_error_twice_fails_after_one_retry()
    {
        var handler = new StubHandler();
        handler.Respond = _ =>
            throw new HttpRequestException("connection refused");
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.JudgeAsync("scenario", "artifact"));
        Assert.Equal(2, handler.Attempts);
    }

    [Fact]
    public async Task Http_error_is_not_retried()
    {
        var handler = new StubHandler();
        handler.Respond = _ => new HttpResponseMessage(
            HttpStatusCode.InternalServerError)
        { Content = new StringContent("boom", Encoding.UTF8, "text/plain") };
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        var error = await Assert.ThrowsAsync<JudgeProtocolException>(
            () => client.JudgeAsync("scenario", "artifact"));
        Assert.Contains("500", error.Message);
        Assert.Equal(1, handler.Attempts);
    }

    [Fact]
    public async Task Mid_read_stream_failure_retries_once_then_succeeds()
    {
        var handler = new StubHandler();
        handler.Respond = attempt => attempt == 0
            ? throw new IOException(
                "Unable to read data from the transport connection.")
            : Ok(StubReply);
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        var verdicts = await client.JudgeAsync("scenario", "artifact");

        Assert.Equal(2, handler.Attempts);
        Assert.True(Assert.Single(verdicts).Plausible);
    }

    [Fact]
    public async Task Socket_failure_retries_once_then_succeeds()
    {
        var handler = new StubHandler();
        handler.Respond = attempt => attempt == 0
            ? throw new SocketException(
                (int)SocketError.ConnectionReset)
            : Ok(StubReply);
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        var verdicts = await client.JudgeAsync("scenario", "artifact");

        Assert.Equal(2, handler.Attempts);
        Assert.True(Assert.Single(verdicts).Plausible);
    }

    [Fact]
    public async Task Empty_reply_retries_once_then_succeeds()
    {
        var handler = new StubHandler();
        handler.Respond = attempt => attempt == 0
            ? Ok(ReasoningNoContentReply)
            : Ok(StubReply);
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        var verdicts = await client.JudgeAsync("scenario", "artifact");

        Assert.Equal(2, handler.Attempts);
        Assert.True(Assert.Single(verdicts).Plausible);
    }

    [Fact]
    public async Task Empty_reply_twice_fails_after_one_retry()
    {
        var handler = new StubHandler();
        handler.Respond = _ => Ok(ReasoningNoContentReply);
        using var client = new JudgeClient(
            new JudgeConfig("https://api.example.test/v1", "stub-key",
                "stub-model"), handler);

        var error = await Assert.ThrowsAsync<JudgeProtocolException>(
            () => client.JudgeAsync("scenario", "artifact"));

        Assert.Contains("reasoning but no content", error.Message);
        Assert.Equal(2, handler.Attempts);
    }

    private const string ReasoningNoContentReply = """
        {
          "choices": [
            {
              "index": 0,
              "message": {
                "role": "assistant",
                "content": null,
                "reasoning": "Let me work through the diaries hour by hour...",
                "reasoning_details": []
              },
              "finish_reason": "length"
            }
          ]
        }
        """;

    private sealed record CapturedRequest(
        string Method, string Uri, string? AuthScheme, string? AuthParameter,
        string Body);

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];
        public Func<int, HttpResponseMessage>? Respond { get; set; }
        public int Attempts { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int attempt = Attempts++;
            string body = await request.Content!.ReadAsStringAsync(
                cancellationToken);
            Requests.Add(new CapturedRequest(
                request.Method.Method, request.RequestUri!.ToString(),
                request.Headers.Authorization?.Scheme,
                request.Headers.Authorization?.Parameter, body));
            return Respond is null ? Ok(StubReply) : Respond(attempt);
        }
    }

    private static HttpResponseMessage Ok(string reply) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(reply, Encoding.UTF8,
                "application/json"),
        };
}
