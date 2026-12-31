using System.Text.Json;
using System.Text.Json.Nodes;
using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>Requests as the edge remembers them. The cases of <c>request.test.ts</c> in the dashboard are among these.</summary>
public class EdgeRequestTests
{
    /// <summary>A request of 12:00 and so many seconds, with some of it said otherwise: "status:502".</summary>
    internal static string Told(int second, params string[] otherwise)
    {
        var all = JsonNode.Parse($$"""
            {"ts":"2026-03-04T12:00:{{second:00}}.120Z","host":"shop.example.com","method":"GET","path":"/v1/orders?limit=20","proto":"HTTP/2.0",
             "status":200,"durationMs":12.4,"bytes":1300,"clientIp":"203.0.113.7","userAgent":"curl/8.7"}
            """)!.AsObject();
        foreach (var one in otherwise.Select(one => one.Split(':', 2))) if (one[1] == "") all.Remove(one[0]); else all[one[0]] = JsonNode.Parse(one[1]);
        return all.ToJsonString();
    }

    internal static IReadOnlyList<EdgeRequest> Read(params string[] told) => EdgeRequest.Of(JsonDocument.Parse($"{{\"entries\":[{string.Join(',', told)}]}}").RootElement);

    private static EdgeRequest One(params string[] otherwise) => Read(Told(1, otherwise))[0];

    [Fact]
    public void ItsKeyIsTheDashboards()
    {
        // As the dashboard's own code gives them.
        Assert.Equal(["wvjl67o803", "262p94epp1d", "ynr2tn6olf"], new[] { "", "a", "GET ü 😀" }.Select(EdgeRequest.Short));
        Assert.Equal(["19xnlpfngkz", "1gvymq9pl6r", "2a5sjbhid1f", "196jh1awolq"], Read(Told(3, "node:\"one\""), Told(2), Told(2), Told(1, "durationMs:7", "node:null")).Select(one => one.Key));
    }

    [Fact]
    public void WhatSaysNeitherWhenNorHowIsNone()
    {
        Assert.Equal([2], Read(Told(1, "ts:"), Told(2), Told(3, "status:"), Told(4, "ts:\"soon\"")).Select(one => one.At.Second));
        Assert.Empty(EdgeRequest.Of(JsonDocument.Parse("""{"entries":null}""").RootElement));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("get orders", true)]
    [InlineData("shop.example.com/v1", true)]
    [InlineData("POST orders", false)]
    [InlineData("5xx", true, "status:502")]
    [InlineData("5XX", true, "status:599")]
    [InlineData("5xx", false)]
    [InlineData("404", true, "status:404")]
    [InlineData("404", true, "path:\"/404\"")]
    [InlineData("404", false)]
    [InlineData("-curl", false)]
    [InlineData("-5xx -bot", true)]
    [InlineData("-", false)]
    [InlineData("203.0.113.7", true)]
    [InlineData("\"curl/8.7 (x)\"", true, "userAgent:\"Curl/8.7 (X)\"")]
    [InlineData("one-a", true, "node:\"one-a\"")]
    [InlineData("5821cf", true, "requestId:\"5821cffd\"")]
    public void ItIsFoundByAnyOfItsWords(string q, bool found, params string[] otherwise) => Assert.Equal(found, EdgeRequest.Matcher(q)(One(otherwise)));

    [Fact]
    public void OnlyWordsAreMarked() => Assert.Equal(["orders", "404"], EdgeRequest.Words("5xx orders -bot 404 2XX"));

    [Fact]
    public void ItFailsFrom500On()
    {
        var line = One("status:503", "durationMs:1300").Line(7);
        Assert.Equal((7, "/v1/orders?limit=20", true), (line.Id, line.Text, line.Fails));
        Assert.Equal(["GET", "503", "1.3 s"], EdgeRequest.Columns.Select(column => line.Cell(column.Id)));
        Assert.False(One("status:404").Line(1).Fails);
        Assert.Equal("Error, " + Format.Time(line.At) + ", GET, 503, 1.3 s, /v1/orders?limit=20", line.Spoken);
    }

    /// <summary>It is told of when it is answered: what its service wrote came before.</summary>
    [Fact]
    public void WhatItsServiceWroteMeanwhileLiesAroundIt()
    {
        var span = One("durationMs:2500").Span;
        Assert.Equal(("2026-03-04T11:59:57.620Z", "2026-03-04T12:00:02.120Z"), (span.From, span.Until));
    }

    [Fact]
    public void ItHasOnlyTheFactsThatAreKnown()
    {
        Assert.Equal(["Status", "Duration", "Size", "Domain", "IP", "User agent", "Protocol"], One().Facts.Select(one => one.Name));
        var all = One("requestId:\"5821\"", "node:\"fsn1 a\"", "userAgent:\"Mozilla/5.0 (X)\"", "bytes:null").Facts;
        Assert.Equal(["200", "12 ms", "—", "shop.example.com", "203.0.113.7", "Mozilla/5.0 (X)", "HTTP/2.0", "5821", "fsn1 a"], all.Select(one => one.Value));
        Assert.Equal(["200", null, null, "shop.example.com", "203.0.113.7", "\"Mozilla/5.0 (X)\"", null, "5821", "\"fsn1 a\""], all.Select(one => one.Like));
        // Each of these words finds it again.
        Assert.All(all.Where(one => one.Like != null), one => Assert.True(EdgeRequest.Matcher(one.Like!)(One("requestId:\"5821\"", "node:\"fsn1 a\"", "userAgent:\"Mozilla/5.0 (X)\""))));
        Assert.Equal("GET https://shop.example.com/v1/orders?limit=20", One().Address);
    }
}
