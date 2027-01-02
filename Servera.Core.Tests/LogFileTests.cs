using System.Text.Json;
using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>The lines of a search, written down.</summary>
public class LogFileTests
{
    private static LogRecord Line(int id, string? message = null, string? attributes = null, string level = "info") => LogRecordTests.Of(message ?? $"line {id}", attributes, level, id, $"2026-03-04T12:00:0{id % 10}Z");

    [Fact]
    public void TheyReadAsTextWithoutColours()
    {
        var failed = Line(1, "\u001b[31msaid \"no\",\nleft\u001b[0m", """{"status": 500}""", "error");
        Assert.Equal("2026-03-04T12:00:02Z api [info] line 2\n2026-03-04T12:00:01Z api [error] said \"no\",\nleft {\"status\":500}", LogFile.Written([Line(2), failed], LogFormat.Text));
        var rows = LogFile.Written([failed, Line(2)], LogFormat.Json).Split('\n');
        var row = JsonDocument.Parse(rows[0]).RootElement;
        Assert.Equal((2, "error", 500, "srv-api-0af3-0"), (rows.Length, row.GetProperty("severity").GetString(), row.GetProperty("attributes").GetProperty("status").GetInt32(), row.GetProperty("tags").GetProperty("replica").GetString()));
        Assert.Equal("timestamp,service,level,message,attributes,deployment,replica\n2026-03-04T12:00:03Z,api,info,\"a \"\"b\"\", c\nd\",\"{\"\"x\"\":1}\",,srv-api-0af3-0", LogFile.Written([Line(3, "a \"b\", c\nd", """{"x": 1}""")], LogFormat.Csv));
        Assert.Matches(@"^api-2026-03-04-\d\d-\d\d$", LogFile.Name("api", new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero)));
    }

    /// <summary>25 lines, ten to a page.</summary>
    private sealed class Pages : ILogSource
    {
        public static readonly LogRecord[] All = [.. Enumerable.Range(0, 25).Select(i => Line(i))];

        public Task<LogPage> Page(string q, LogSpan span, string? before = null, string? after = null, int limit = 300, CancellationToken stop = default)
        {
            stop.ThrowIfCancellationRequested();
            var found = All.Where(one => before == null || one.Id < int.Parse(before, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return Task.FromResult(new LogPage([.. found.TakeLast(10)], found.Length > 10, $"{found.TakeLast(10).FirstOrDefault()?.Id}"));
        }

        public Task<LogPage?> Around(long line, int count, CancellationToken stop = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AllOfThemAreReadBackToTheFirst()
    {
        var (stop, seen) = (TestContext.Current.CancellationToken, new List<int>());
        Assert.Equal(Pages.All, await LogFile.All(new Pages(), "", new("1h"), seen.Add, stop));
        Assert.Equal([10, 20, 25], seen);
        // The most a file holds are the newest.
        Assert.Equal(Pages.All[^12..], await LogFile.All(new Pages(), "", new("1h"), _ => { }, stop, most: 12));
        using var left = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => LogFile.All(new Pages(), "", new("1h"), _ => left.Cancel(), left.Token));
    }
}
