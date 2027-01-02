using System.Text.Json;
using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>A line as the installation keeps it, and as it is read.</summary>
public class LogRecordTests
{
    internal const string Ts = "2026-12-22T01:02:03.500Z";
    private const string Pid = """ "time": 1797901323400, "pid": 1, """;

    internal static LogRecord Of(string message = "", string? attributes = null, string level = "info", long id = 1, string ts = Ts, string stream = "stdout", string replica = "srv-api-0af3-0") =>
        LogRecord.Of(JsonDocument.Parse($$"""
        {"id": {{id}}, "ts": "{{ts}}", "serviceId": "01a2835f-a361-7494-87a2-7c36ceb590f0", "service": "api", "deploymentId": null, "replica": "{{replica}}", "stream": "{{stream}}", "level": "{{level}}",
         "message": {{JsonSerializer.Serialize(message)}}{{(attributes == null ? "" : $", \"attributes\": {attributes}")}} }
        """).RootElement)!;

    private static (string, string)[] Fields(LogRecord line) => [.. line.Line.Fields.Select(one => (one.Name, one.Value))];

    [Theory]
    [InlineData("2026-12-22 01:02:03.123 UTC [64] LOG:  checkpoint", "[64] LOG:  checkpoint")]
    [InlineData("[2026-12-22T01:02:03Z] started", "started")]
    [InlineData("2026/12/22 04:02:02 [notice] in Istanbul", "[notice] in Istanbul")]
    [InlineData("2026-12-20 01:02:03 replayed", "2026-12-20 01:02:03 replayed")]
    [InlineData("2026-12-22 01:07:41 due then", "2026-12-22 01:07:41 due then")]
    [InlineData("2026-12-22 01:02:03 ", "2026-12-22 01:02:03 ")]
    public void ItLosesTheTimeItRepeatsInAnyZone(string text, string read) => Assert.Equal(read, LogText.WithoutStamp(text, LogText.Moment(Ts)!.Value));

    [Theory]
    [InlineData("\u001b[32mReady\u001b[39m in 1.2s\n\n", "Ready in 1.2s")]
    [InlineData(" GET /cart 200 in 30ms", "GET /cart 200 in 30ms")]
    [InlineData("    at total (/app/cart.js:22:31)", "    at total (/app/cart.js:22:31)")]
    [InlineData("\tat total", "    at total")]
    public void ItBeginsAtItsFirstWordButKeepsWhatIsSetIn(string message, string read) => Assert.Equal(read, Of(message).Line.Text);

    [Fact]
    public void ItShowsItsFieldsWithoutWhatEveryLineHas()
    {
        var line = Of("request completed", "{" + Pid + """ "hostname": "x", "v": 1, "status": 200, "route": "/v1/orders"}""");
        Assert.Equal([("status", "200"), ("route", "/v1/orders")], Fields(line));
        Assert.Equal(("api", "#1", null), (line.Line.Cell("service"), line.Line.Cell("replica"), line.Line.Cell("other")));
        // A time of another day says something.
        Assert.Equal([("ts", "2026-12-20T00:00:00Z")], Fields(Of("x", """{"ts": "2026-12-20T00:00:00Z"}""")));
    }

    [Fact]
    public void AFieldIsOneShortLine()
    {
        var failed = Of("charge failed", """{"err": {"type": "TimeoutError", "message": "took too long", "stack": "TimeoutError: took too long\n    at charge"}}""", "error");
        Assert.Equal([("err", "TimeoutError: took too long")], Fields(failed));
        Assert.True(failed.Line.Fails);
        Assert.Equal([("sql", "select 1 from a")], Fields(Of("x", """{"sql": "select 1\n   from a"}""")));
        Assert.Equal(160, Fields(Of("x", $$"""{"a": "{{new string('x', 300)}}"}"""))[0].Item2.Length);
        // JSON without a message is its fields.
        var bare = Of("""{"id":"evt_1","live":true}""", """{"id": "evt_1", "live": true}""");
        Assert.Equal("", bare.Line.Text);
        Assert.Equal([("id", "evt_1"), ("live", "true")], Fields(bare));
    }

    [Fact]
    public void WhatItPrintsAndWhatItWarnsOfAreTwoPlaces()
    {
        Assert.Equal(("srv-api-0af3-0", "srv-api-0af3-0 stderr"), (Of("x").Line.Place, Of("x", stream: "stderr").Line.Place));
        Assert.Equal("01a2835f-a361-7494-87a2-7c36ceb590f0", Of("x", replica: "").Line.Place);
    }

    [Fact]
    public void AFieldInsideAnotherHasItsWholeName()
    {
        var facts = Of("x", """{"status": 200, "note": "", "gone": null, "tags": ["a", "b"], "err": {"type": "TimeoutError", "at": {"file": "pay.js"}}, "empty": {}}""").Facts;
        Assert.Equal([new("status", "200", true), new("note", "", false), new("gone", "null", false), new("tags", """["a","b"]""", false), new("err.type", "TimeoutError", false), new("err.at.file", "pay.js", false), new("empty", "{}", false)], facts);
        // It ends with what every line of the program has.
        Assert.Equal(["status", "time", "pid"], Of("x", "{" + Pid + """ "status": 200}""").Facts.Select(one => one.Name));
        Assert.Empty(Of("ready").Facts);
    }

    [Fact]
    public void AllOfItIsCopiedAsJson()
    {
        var project = Guid.Parse("01a2835f-8abb-71ae-ba42-734f77c3e087");
        var said = JsonDocument.Parse(Of("größer <1>", """{"n": 1.50, "deep": {"a": [1]}}""", "warn").Json("all of it", project)).RootElement;
        Assert.Equal((Ts, "all of it", "warn", "1.50"), (said.GetProperty("timestamp").GetString(), said.GetProperty("message").GetString(), said.GetProperty("severity").GetString(), said.GetProperty("attributes").GetProperty("n").GetRawText()));
        var tags = said.GetProperty("tags");
        Assert.Equal((project, "api", "", "stdout"), (tags.GetProperty("project").GetGuid(), tags.GetProperty("serviceName").GetString(), tags.GetProperty("deployment").GetString(), tags.GetProperty("stream").GetString()));
        Assert.False(tags.TryGetProperty("environment", out _));
        Assert.Contains("\"message\":\"größer <1>\"", Of("größer <1>").Json());
        Assert.StartsWith("{\n  \"timestamp\"", Of("x").Json(reads: true));
    }

    [Fact]
    public void APageIsReadAsFarAsItCanBe()
    {
        static LogPage Page(string answer) => LogPage.Of(JsonDocument.Parse(answer).RootElement);
        var page = Page("""{"entries": [{"id": 9007199254740993, "ts": "2026-12-28T10:00:00.1234567Z", "message": "hi"}, {"ts": "2026-12-28T10:00:00Z"}, {"id": 3, "ts": "soon"}], "hasMore": true}""");
        Assert.Equal((1, true, "2026-12-28T10:00:00.1234567Z_9007199254740993"), (page.Lines.Count, page.More, page.Oldest));
        Assert.Equal(("info", "stdout", "2026-12-28T10:00:00.1234567Z_9007199254740994"), (page.Lines[0].Level, page.Lines[0].Stream, page.Lines[0].Cursor(1)));
        Assert.Equal((0, false, null), Page("""{"entries": null}""") is var none ? (none.Lines.Count, none.More, none.Oldest) : default);
    }
}
