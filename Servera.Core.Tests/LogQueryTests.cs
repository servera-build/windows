using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>The search of the logs, on this side of the server.</summary>
public class LogQueryTests
{
    private static readonly LogVocabulary Known = new(["api", "worker", "my api"], () => ["route", "status", "level2"], name => name == "status" ? ["200", "404"] : []);

    private static string[] Offers(string text, LogVocabulary? known = null) => [.. LogQuery.Offers(text, known ?? Known).Select(one => one.Text)];

    [Fact]
    public void ItIsReadAsTheServerReadsIt()
    {
        Assert.Equal(["a", "\"b c\"", "@route:\"/x y\"", "-d"], LogQuery.Tokens("a  \"b c\" @route:\"/x y\" -d"));
        Assert.Equal(["connection reset", "timeout", "time", "late", "x"], LogQuery.Words("time \"connection reset\" @level:error -healthcheck OR timeout*late AND x"));
        Assert.Empty(LogQuery.Words("@level:error"));
    }

    [Fact]
    public void ItTakesAValueALineHas()
    {
        Assert.Equal("@status:200", LogQuery.Filter("status", "200"));
        Assert.Equal("-@service:\"my api\"", LogQuery.Filter("service", "my api", not: true));
        Assert.Equal("@err:\"he said *no*and left\"", LogQuery.Filter("err", "he said \"no\"\nand left"));
        Assert.Equal($"@sql:{new string('x', 80)}*", LogQuery.Filter("sql", new('x', 200)));
    }

    [Theory]
    [InlineData("", "@a:1")]
    [InlineData("timeout", "timeout @a:1")]
    [InlineData("x OR y", "x @a:1 OR y @a:1")]
    [InlineData("timeout @a:1", "timeout @a:1")]
    [InlineData("x or @a:1", "x @a:1 OR @a:1")]
    public void ItIsNarrowedInEachOfItsWaysAndOnce(string q, string narrowed) => Assert.Equal(narrowed, LogQuery.Narrowed(q, "@a:1"));

    [Theory]
    [InlineData("a b or c", "a b|c")]
    [InlineData("OR a OR or b OR", "|a|b")]
    [InlineData("", "")]
    public void ItHasAWayBetweenEachOrAndTheNext(string q, string ways) => Assert.Equal(ways, string.Join('|', LogQuery.Ways(q).Select(way => string.Join(' ', way))));

    [Fact]
    public void ItIsNotTriedWhileAWordOfItIsHalfWritten()
    {
        Assert.All(["", "time", "@level:error", "a -@x:1", "\"a b\""], text => Assert.True(LogQuery.Readable(text)));
        Assert.All(["@", "@lev", "@level:", "-", "-@level:", "\"a b", "@x:\"a b"], text => Assert.False(LogQuery.Readable(text)));
        // It waits for the value of a tag that has begun.
        var known = new LogVocabulary(["api", "api-jobs"], () => [], name => name == "status" ? ["200"] : []);
        Assert.All(["@level:er", "-@service:ap", "a @status:2", "@level:ERR"], text => Assert.False(LogQuery.Readable(text, known)));
        Assert.All(["@level:error", "@service:api", "@status:2*", "@status:404", "@route:/a", "er", "@level:er "], text => Assert.True(LogQuery.Readable(text, known)));
    }

    [Fact]
    public void ItOffersWhatCanBeSaidNext()
    {
        Assert.Equal(["@level:error", "@service:", "@level:", "@deployment:", "@replica:", "@route:", "@status:", "@level2:"], Offers(""));
        Assert.DoesNotContain("@level:error", Offers("timeout "));
        Assert.Equal(["@level:", "@level2:"], Offers("@le"));
        Assert.Equal(["-@service:api", "-@service:worker", "-@service:\"my api\""], Offers("x -@service:"));
        Assert.Equal(["@status:404"], Offers("@status:4"));
        Assert.Empty(Offers("@status:404"));
        // What a plain word may name.
        Assert.Equal(["@level:error"], Offers("err"));
        Assert.Equal(["@service:worker"], Offers("wo"));
        Assert.All(["w", "\"api"], text => Assert.Empty(Offers(text)));
        Assert.DoesNotContain("@service:", Offers("", Known with { Services = [] }));
    }

    [Fact]
    public void AnOfferTakesThePlaceOfTheWord()
    {
        Assert.Equal("x -@service:", LogQuery.Taken("x -@ser", new("-@service:", false)));
        Assert.Equal("x -@service:api ", LogQuery.Taken("x -@service:a", new("-@service:api", true)));
        Assert.Equal("@service:\"my api\" ", LogQuery.Taken("@service:\"my", new("@service:\"my api\"", true)));
        Assert.Equal(("\"b c", ""), (LogQuery.LastWord("a \"b c"), LogQuery.LastWord("a ")));
    }

    [Fact]
    public void TheLinesAtHandSayWhichFieldsThereAre()
    {
        LogRecord[] lines =
        [
            LogRecordTests.Of("a", """{"status": 200, "route": "/a", "req": {"id": 1}}"""), LogRecordTests.Of("b", """{"status": 404, "ok": false}""", replica: "srv-api-0af3-1"),
            LogRecordTests.Of("c", """{"status": 200}"""), LogRecordTests.Of("d"),
        ];
        Assert.Equal(["ok", "req", "route", "status"], LogQuery.FieldsOf(lines));
        Assert.Equal(["200", "404"], LogQuery.ValuesOf(lines, "status"));
        Assert.Equal(["false"], LogQuery.ValuesOf(lines, "ok"));
        Assert.Equal(["srv-api-0af3-0", "srv-api-0af3-1"], LogQuery.ValuesOf(lines, "replica"));
        Assert.All(["req", "deployment"], name => Assert.Empty(LogQuery.ValuesOf(lines, name)));
    }
}
