using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MikeSurvival.E2E.Judge.Tests;

/// <summary>The narrative strip: the simulator's meters come out, the
/// person's day and their own words stay. The naive-reader prompt carries
/// no model vocabulary. The naive reader's verdict parses the way the
/// plausibility verdicts do.</summary>
public sealed class NaiveReaderJudgeUnitTests
{
    private const string CannedDayLogs = """
        # Days 4–6 — Three Consecutive March Days

        Three days in a row of the same prescribed day: a four-hour loaded march with a 16 kg pack, 06:00 to 10:00 each morning, at 6.5 km/h; the midday ration; then an hour hauling the 20 kg water can in one hand, 11:00 to 12:00 at 4 km/h. Field rations of ~2400 kcal/day (breakfast 700 kcal, midday ration 800 kcal, dinner 900 kcal) — light for this workload, and the body pays for it: overnight recovery runs on what was eaten, so each morning starts poorer than the last. Eight hours of sleep each night.

        **March day 1 of 3**

        | Time | Terrain | Load | Pace | Distance | Food | Legs |
        |---|---|---|---|---|---|---|
        | 06:00 | camp | 16 kg | — | 0.0 km | breakfast 700 kcal | woke fresh — legs feel fresh and strong |
        | 07:00–08:00 | road | 16 kg | 6.5 km/h | 6.48 km | — | legs feel heavy; heaviest one-hand carry 44 kg; every reported act available |
        | 11:00–12:00 | road | 20 kg | 4.0 km/h | 3.96 km | — | gasping — can't get enough air; legs like lead; heaviest one-hand carry 43 kg; every reported act available |
        | 13:00–14:00 | road | 25 kg | 5.9 km/h | 5.86 km | — | capped — the pace cap holds while the legs refill; it lifts when you stop; heaviest one-hand carry 43 kg; refused for force: strike |
        | 18:00 | camp | 20 kg | — | 0.0 km | dinner 900 kcal | gasping — can't get enough air; legs like lead; march day 1 complete — 29.9 km day total (25.9 km marching) |
        | 22:00–06:00 | slept | — | — | — | — | one march in, and the legs woke heavy; breathing hard |
        """;

    [Fact]
    public void Strip_removes_meters_and_keeps_the_story()
    {
        var narrative = DiaryNarrative.FromDayLogs(CannedDayLogs);

        Assert.DoesNotContain("heaviest one-hand carry", narrative);
        Assert.DoesNotContain("every reported act available", narrative);
        Assert.DoesNotContain("refused for force", narrative);
        Assert.DoesNotContain("pace cap holds", narrative);
        Assert.DoesNotContain("the body pays for it", narrative);
        Assert.DoesNotContain("overnight recovery runs on", narrative);

        // The canned diary carries the composed felt prose only: the three
        // component voices' words, and no body-part note naming the legs
        // what the felt line already speaks for.
        Assert.DoesNotContain("holding pace", narrative);
        Assert.DoesNotContain("failing legs", narrative);

        Assert.Contains("legs feel fresh and strong", narrative);
        Assert.Contains("legs feel heavy", narrative);
        Assert.Contains("legs like lead", narrative);
        Assert.Contains("legs worn out", narrative);
        Assert.Contains("How they felt", narrative);
        Assert.Contains("|---|---|---|---|---|---|---|", narrative);

        Assert.Contains("6.5 km/h", narrative);
        Assert.Contains("6.48 km", narrative);
        Assert.Contains("breakfast 700 kcal", narrative);
        Assert.Contains("16 kg", narrative);
        Assert.Contains("Field rations of ~2400 kcal/day", narrative);
        Assert.Contains("light for this workload", narrative);
        Assert.Contains("29.9 km day total", narrative);
        Assert.Contains("# Days 4–6 — Three Consecutive March Days", narrative);
    }

    [Fact]
    public void Smell_prompts_carry_no_model_vocabulary()
    {
        foreach (var prompt in new[]
                 {
                     JudgePrompt.NaiveReaderSystemPrompt, JudgePrompt.NaiveReaderScenario,
                 })
        foreach (var word in new[]
                 {
                     "glycogen", "tank", "watts", "muscle damage", "refill cap",
                 })
            Assert.DoesNotContain(word, prompt,
                StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Smell_reply_parses_to_verdicts()
    {
        var verdicts = VerdictParser.ParseFeelReal(
            """
            Sure — here is my read:
            [
              {"day": "Day 1 — Hill Walk", "feelsReal": true, "offNotes": []},
              {"day": "Days 4–6", "feelsReal": false,
               "offNotes": ["the legs snap back overnight", "too convenient"]}
            ]
            """);
        Assert.Equal(2, verdicts.Count);
        Assert.True(verdicts[0].FeelsReal);
        Assert.Empty(verdicts[0].OffNotes);
        Assert.False(verdicts[1].FeelsReal);
        Assert.Equal(2, verdicts[1].OffNotes.Count);
        Assert.Contains("too convenient", verdicts[1].OffNotes[1]);
    }

    [Fact]
    public void FeelReal_reply_without_json_is_a_plain_error()
    {
        var error = Assert.Throws<JudgeProtocolException>(
            () => VerdictParser.ParseFeelReal("It all seems fine to me."));
        Assert.Contains("holds no JSON", error.Message);
    }

    [Fact]
    public async Task FeelReal_call_uses_the_naive_reader_prompt_and_schema()
    {
        var replies = new Queue<string>([
            """
            {"choices":[{"index":0,"message":{"role":"assistant",
              "content":"[\n  {\"day\": \"Day 1\", \"feelsReal\": true, \"offNotes\": []}\n]"},
              "finish_reason":"stop"}]}
            """,
        ]);
        var handler = new RecordingHandler(() => replies.Dequeue());
        var config = new JudgeConfig(
            "https://api.example.test/v1", "stub-key", "stub-model");
        using var client = new JudgeClient(config, handler);

        var verdicts = await client.JudgeFeelRealAsync(
            JudgePrompt.NaiveReaderScenario, "narrative text");

        var request = Assert.Single(handler.Requests);
        using var json = JsonDocument.Parse(request.Body);
        var messages = json.RootElement.GetProperty("messages");
        var system = messages[0].GetProperty("content").GetString()!;
        Assert.Contains("not a physiologist", system);
        Assert.DoesNotContain("implausibleElements", system);
        Assert.Contains("feelsReal", system);
        Assert.Contains("narrative text",
            messages[1].GetProperty("content").GetString());
        Assert.True(Assert.Single(verdicts).FeelsReal);
    }

    private sealed class RecordingHandler(
        Func<string> nextReply) : HttpMessageHandler
    {
        public List<(string Method, string Uri, string Body)> Requests { get; } =
            [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = await request.Content!.ReadAsStringAsync(
                cancellationToken);
            Requests.Add((request.Method.Method,
                request.RequestUri!.ToString(), body));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(nextReply(), Encoding.UTF8,
                    "application/json"),
            };
        }
    }
}
