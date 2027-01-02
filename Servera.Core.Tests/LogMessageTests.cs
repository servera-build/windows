using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>Lines that make one message, also when another service writes between two of them.</summary>
public class LogMessageTests
{
    private static LogLine Line(long id, double seconds, string text, string? place = "", bool fails = false) =>
        new(id, new DateTimeOffset(2026, 3, 4, 12, 0, 0, TimeSpan.Zero).AddSeconds(seconds), text, fails) { Place = place, Cells = [("service", place ?? "")] };

    private static LogLine[] Written(string text) => [.. text.Split('\n').Select((one, i) => Line(i + 1, i / 100.0, one))];

    private static string[] Firsts(string text) => Written(text) is var lines ? [.. lines.Where((_, i) => LogMessages.Of(lines).Begins(i)).Select(line => line.Text)] : [];

    private static LogMark[] Marks(params LogLine[] lines)
    {
        var layout = new LogLayout((text, _, _) => [0..text.Length]);
        layout.Lay(lines, new() { Width = 1000, Letter = 8, Row = 20 });
        return [.. layout.Items.Select(one => one.Mark)];
    }

    [Theory]
    [InlineData("Error: refused\n    at a (b.js:1:2)\n    at c (d.js:3:4) {\n  code: 1,\n}\nretrying", "Error: refused", "retrying")]
    [InlineData("java.io.IOException: gone\n\tat a.B.c(B.java:1)\nCaused by: x\n\t... 3 more\nready", "java.io.IOException: gone", "ready")]
    [InlineData("Traceback (most recent call last):\n  File \"a.py\", line 1, in <module>\n    a()\n    ~^^\nValueError: no\nready", "Traceback (most recent call last):", "ready")]
    [InlineData("Traceback (most recent call last):\n  File \"a.py\", line 1, in <module>\n    a()\nrequests.exceptions.ReadTimeout: no\nready", "Traceback (most recent call last):", "ready")]
    [InlineData("panic: nil map\n\ngoroutine 1 [running]:\nmain.(*S).do(0x1, {0x2, 0x3})\n\t/a/main.go:1 +0x1\nmain.main()\n\t/a/main.go:9 +0x2\ncreated by main.run in goroutine 1\n\t/a/main.go:4 +0x3\nready", "panic: nil map", "ready")]
    [InlineData("PHP Fatal error:  Uncaught Exception: x in /a.php:3\nStack trace:\n#0 /a.php(7): b()\n#1 {main}\n  thrown in /a.php on line 3\nready", "PHP Fatal error:  Uncaught Exception: x in /a.php:3", "ready")]
    [InlineData("listening\nmain.main()\nTimeoutError: took too long", "listening", "main.main()", "TimeoutError: took too long")]
    [InlineData("TimeoutError: one\n    at a (b.js:1:2)\nTimeoutError: two\n    at a (b.js:1:2)", "TimeoutError: one", "TimeoutError: two")]
    [InlineData("#12 is on its way\n#13 is on its way", "#12 is on its way", "#13 is on its way")]
    // A tab is four spaces by the time a line is shown.
    public void AMessageHoldsAStackTraceWhateverWroteIt(string text, params string[] firsts) => Assert.Equal(firsts, Firsts(text.Replace("\t", "    ")));

    [Fact]
    public void ItIsFoundFromAnyOfItsLines()
    {
        var all = LogMessages.Of(Written("ready\nError: refused\n    at a (b.js:1:2)\n    at c (d.js:3:4)\nready"));
        foreach (var at in new[] { 1, 2, 3 }) Assert.Equal([1, 2, 3], all.Message(at));
        Assert.Equal([0, 4], all.Message(0).Concat(all.Message(4)));
    }

    [Fact]
    public void ItStaysOneWhenAnotherWritesInBetween()
    {
        LogLine[] lines =
        [
            Line(1, 0, "TypeError: x is undefined", "api", true), Line(2, 0, "job 7 done", "worker"), Line(3, 0, "    at pay (pay.js:3:1)", "api"), Line(4, 0, "job 8 done", "worker"),
            Line(5, 0, "  took 3 ms", "worker"), Line(6, 0, "    at main (main.js:9:1)", "api"), Line(7, 0, "Listening on :80", "api"), Line(8, 5, "    at late (late.js:1:1)", "api"), Line(9, 0, "  nobody's", null),
        ];
        var all = LogMessages.Of(lines);
        foreach (var at in new[] { 0, 2, 5 }) Assert.Equal([0, 2, 5], all.Message(at));
        Assert.Equal([1], all.Message(1));
        Assert.Equal([3, 4], all.Message(4));
        // What comes seconds later is no part of it, and one that nobody knows the place of stands alone.
        Assert.Equal([7, 8], all.Message(7).Concat(all.Message(8)));
        Assert.Equal([1, 2, 4, 7, 8, 9], lines.Where((_, i) => all.Begins(i)).Select(line => line.Id));

        // Its red goes on, and a line right after another's shows who wrote it.
        var marks = Marks(lines);
        Assert.Equal([1, 3, 6], lines.Where((_, i) => marks[i].HasFlag(LogMark.Fails)).Select(line => line.Id));
        Assert.Equal([5], lines.Where((_, i) => marks[i].HasFlag(LogMark.GoesOn)).Select(line => line.Id));
    }

    [Fact]
    public void ItIsSaidInOneBreath()
    {
        static int Lines(double seconds) => LogMessages.Of([Line(1, 0, "Error: refused"), Line(2, seconds, "    at a (b.js:1:2)")]).Message(0).Count;
        Assert.Equal((2, 1), (Lines(0.9), Lines(1)));
    }

    [Fact]
    public void ALineStandsToTheOneBefore()
    {
        const LogMark near = LogMark.SameTime | LogMark.SameService | LogMark.SamePlace;
        var head = Line(1, 1.1, "Error: connect ECONNREFUSED", "worker", true);
        var frame = Line(2, 1.2, "    at Worker.process (worker.js:88)", "worker");
        LogMark After(LogLine line, LogLine? before = null) => Marks(before ?? head, line)[1];
        Assert.Equal(LogMark.GoesOn | LogMark.Fails | near, After(frame));
        Assert.Equal(LogMark.SameTime, After(frame with { Place = "api", Cells = [("service", "api")] }));
        Assert.Equal(LogMark.SameService | LogMark.SamePlace, After(Line(2, 4, frame.Text, "worker")));
        Assert.Equal(near, After(Line(2, 1.2, "retrying in 2 s", "worker")));
        // Another replica of the same service, and one that nobody knows the place of.
        Assert.Equal(LogMark.SameTime | LogMark.SameService, After(Line(2, 1.2, "ready", "api-2") with { Cells = [("service", "api")] }, Line(1, 1.1, "ready", "api-1") with { Cells = [("service", "api")] }));
        Assert.Equal(LogMark.SameTime, After(frame with { Place = null }, head with { Place = null }));
        // A new second has its own time, even a moment later.
        Assert.Equal(LogMark.SameService | LogMark.SamePlace, After(Line(2, 2, "later", "worker"), Line(1, 1.99, "before", "worker")));
    }

    [Fact]
    public void ASecondIsNotSaidAgainInsideAMessage()
    {
        string[] texts = ["Error: no", .. Enumerable.Repeat("    at a (b.js:1)", 10), "ready", "ready"];
        var marks = Marks([.. texts.Select((text, i) => Line(i + 1, i / 100.0, text))]);
        Assert.Equal([0, 11], Enumerable.Range(0, texts.Length).Where(i => !marks[i].HasFlag(LogMark.SameTime)));
    }

    [Fact]
    public void AllThatAMessageSaysIsCopied()
    {
        var layout = new LogLayout((text, _, _) => [0..text.Length]);
        layout.Lay(Written("ready\nError: no\n    at a (b.js:1:2)"), new() { Width = 1000, Letter = 8, Row = 20 });
        Assert.Equal("Error: no\r\n    at a (b.js:1:2)", layout.Text(layout.Message(3)));
        Assert.Empty(layout.Message(99));
        Assert.Empty(layout.Message(null));
        Assert.Equal([true, true, false], Enumerable.Range(0, 3).Select(layout.Begins));
        // They stand as close as the rows of one that is wrapped.
        Assert.Equal([24, 22, 22], layout.Items.Select(one => one.Height));
    }
}
