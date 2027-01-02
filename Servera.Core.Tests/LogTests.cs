using Servera.Core.Log;
using Servera.Core.Model;

namespace Servera.Core.Tests;

/// <summary>A log's lines: what of them is shown, and where each stands.</summary>
public class LogTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Rows of 20 letters: 10 wide and 20 high each, 10 from the edges.</summary>
    private static readonly LogLook Look = new() { Width = 10 + 80 + 16 + 200 + 10, Inset = 10, Letter = 10, Row = 20 };

    private static LogLayout Laid(params LogLine[] lines) => Laid(Look, lines);

    /// <summary>Letters of another width are twice as wide here.</summary>
    private static LogLayout Laid(LogLook look, params LogLine[] lines)
    {
        var layout = new LogLayout((text, width, _) => [.. text.Chunk((int)(width / 20)).Select((part, i) => (i * (int)(width / 20))..(i * (int)(width / 20) + part.Length))]);
        layout.Lay(lines, look);
        return layout;
    }

    private static LogLine Line(long id, string text, double seconds = 0) => new(id, Noon.AddSeconds(seconds), text);

    private static string[] Rows(string text) => [.. Laid(Line(1, text)).Items[0].Rows.Select(row => text[row])];

    [Theory]
    [InlineData("▸ Cloning", null, "Cloning", false, false)]
    [InlineData("✔ Deployment is live", null, "Deployment is live", false, false)]
    [InlineData("✖ Build failed", null, "Build failed", true, false)]
    [InlineData("  │ npm warn", null, "  npm warn", false, true)]
    [InlineData("  │ Error: no", "error", "  Error: no", true, false)]
    [InlineData("\tat main.go:3", null, "    at main.go:3", false, true)]
    [InlineData("\u001b[32m+ ok\u001b[0m\r", null, "+ ok", false, false)]
    [InlineData("\u001b]8;;https://a.dev\u0007link", null, "link", false, false)]
    [InlineData("", null, "", false, false)]
    public void ALineWithoutTheMarksForATerminal(string line, string? level, string text, bool fails, bool under)
    {
        var read = LogLine.Of(new(7, Noon, "build", level, line));
        Assert.Equal((7, Noon, text, fails, under), (read.Id, read.At, read.Text, read.Fails, read.Under));
    }

    [Fact]
    public void ItIsReadAloudWithItsTime()
    {
        var time = Noon.LocalDateTime.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(($"{time}, ready", $"Error, {time}, no"), (Line(1, "  ready").Spoken, (Line(1, "no") with { Fails = true }).Spoken));
        Assert.Equal($"{time}, api, #2, done, status 200", (Line(1, "done") with { Cells = [("service", "api"), ("replica", "#2")], Fields = [new("status", "200")] }).Spoken);
    }

    [Fact]
    public void ALongLineIsBrokenAtASpace()
    {
        Assert.Equal(["short"], Rows("short"));
        Assert.Equal([""], Rows(""));
        Assert.Equal(["exactly twenty of it"], Rows("exactly twenty of it"));
        Assert.Equal(["exactly twenty of it", "and more"], Rows("exactly twenty of it and more"));
        Assert.Equal(["the one before  ", "breaks-somewhere"], Rows("the one before   breaks-somewhere"));
        // A word that has no room in a row is broken where the row ends, with what stands before it.
        Assert.Equal(["at abcdefghijklmnopq", "rstuvwxyz0123456789"], Rows("at abcdefghijklmnopqrstuvwxyz0123456789"));
        // What sets a line in is no place to break it.
        Assert.Equal(["    abcdefghijklmnop", "q"], Rows("    abcdefghijklmnopq"));
        // Signs of Europe's languages and of progress bars are as wide as letters, others are measured.
        Assert.True(Laid(Line(1, "Größe │ ████ 50 % – привет")).Items[0].Shape.Even);
        Assert.Equal(["构建完成构建完成构建", "完成"], Rows("构建完成构建完成构建完成"));
        // What a program wrote over several lines stands on as many rows.
        Assert.Equal(["{", "  a", "", "}"], Rows("{\n  a\n\n}"));
        Assert.False(Laid(Line(1, "e\u0301")).Items[0].Shape.Even);
    }

    [Fact]
    public void EveryLineHasItsPlace()
    {
        var layout = Laid(Line(3, "a"), Line(5, "exactly twenty of it and more", 0.4), Line(6, "", 1.2));
        Assert.Equal([(8, 24), (32, 44), (76, 24)], layout.Items.Select(one => (one.Y, one.Height)));
        Assert.Equal([false, true, false], layout.Items.Select(one => one.Is(LogMark.SameTime)));
        Assert.Equal((100, 1, null), (layout.Height, layout.Place(5), layout.Place(4)));
        Assert.Equal([0, 0, 1, 1, 2, 2], new double[] { -5, 31, 32, 75, 76, 500 }.Select(y => layout.At(y)));
        Assert.Null(Laid().At(0));
        // A row that is wider has room for what was two.
        layout.Lay([Line(5, "exactly twenty of it and more")], Look with { Width = 1000 });
        Assert.Equal(24, layout.Items[0].Height);
    }

    [Fact]
    public void ASecondThatGoesOnIsSaidAgain()
    {
        var layout = Laid([.. Enumerable.Range(1, 18).Select(i => Line(i, "x"))]);
        Assert.Equal([0, 8, 16], Enumerable.Range(0, 18).Where(i => !layout.Items[i].Is(LogMark.SameTime)));
    }

    [Fact]
    public void APointMeansALetter()
    {
        var layout = Laid(Line(1, "hello"), Line(2, "exactly twenty of it and more"), Line(3, "构建完成构建完成构建完成"));
        LogSpot? Spot(double x, double y) => layout.Spot(x, y, (_, _, x) => x > 15 ? 2 : 1);
        // The texts begin at 106, and each letter is 10 wide.
        Assert.Equal(new(1, 0), Spot(20, 15));
        Assert.Equal(new(1, 2), Spot(124, 15));
        Assert.Equal(new(1, 3), Spot(132, 15));
        Assert.Equal(new(1, 5), Spot(900, 15));
        Assert.Equal(new(2, 21), Spot(106, 60));
        Assert.Equal(new(2, 29), Spot(900, 60));
        Assert.Equal(new(3, 1), Spot(110, 80));
        Assert.Equal(new(3, 12), Spot(126, 105));
        // Above all of them is the beginning, below all the end.
        Assert.Equal((new(1, 0), new(3, 12)), (Spot(500, 0), Spot(0, 900)));
        Assert.Null(Laid().Spot(0, 0, (_, _, _) => 0));
    }

    [Fact]
    public void WhatIsMarkedIsCopiedInTheOrderItIsRead()
    {
        var layout = Laid(Line(1, "hello"), Line(2, "there"), Line(9, "you"));
        var marked = layout.Marked(new(9, 1), new(1, 3))!.Value;
        Assert.Equal(((0, 3), (2, 1)), marked);
        Assert.Equal("lo\r\nthere\r\ny", layout.Text(marked));
        Assert.Equal([3..5, 0..5, 0..1], Enumerable.Range(0, 3).Select(i => LogLayout.Marked(marked, i, layout.Items[i].Text.Length)));
        Assert.Equal("ell", layout.Text(layout.Marked(new(1, 4), new(1, 1))!.Value));
        Assert.Null(LogLayout.Marked(marked, 3, 5));
        Assert.Null(LogLayout.Marked(null, 0, 5));
        // Nothing lies between, or a line is gone.
        Assert.Null(layout.Marked(new(1, 3), new(1, 3)));
        Assert.Null(layout.Marked(new(1, 3), new(4, 0)));
    }

    [Fact]
    public void AWordIsFoundWhateverItsCapitals()
    {
        Assert.Equal([0..5, 10..15], LogLayout.Hits("Error: an ERROR", "error"));
        Assert.Equal([0..2, 2..4], LogLayout.Hits("aaaaa", "aa"));
        Assert.Empty(LogLayout.Hits("Error", ""));
        Assert.Empty(LogLayout.Hits("", "x"));
        // Only those that are seen are looked for, also where only an end of one is.
        Assert.Equal([10..15], LogLayout.Hits("Error: an error, no Error", "error", 11..13));
        Assert.Equal([0..5], LogLayout.Hits("Error: an error", "error", 4..9));
        Assert.Empty(LogLayout.Hits("Error: an error", "error", 5..10));
        // Several words: in order, and one place where they lie over each other.
        Assert.Equal([0..4, 9..13], LogLayout.Hits("Time and TIME again", ["time"]));
        Assert.Equal([0..6, 7..10], LogLayout.Hits("abcdef abc", ["cdef", "abc"]));
    }

    [Fact]
    public void OnlyTheRowsInSightAreDrawn()
    {
        var layout = Laid(Line(1, new string('x', 200)));
        // Ten rows of 20, the first from 10 on.
        Assert.Equal((10, 10), (layout.Items[0].Rows.Count, layout.RowsY(layout.Items[0])));
        Range InSight(double top, double bottom) => layout.InSight(layout.Items[0], top, bottom);
        Assert.Equal([0..10, 0..1, 1..3, 2..3, 9..10], [InSight(0, 900), InSight(0, 30), InSight(30, 70), InSight(69, 70), InSight(209, 900)]);
        Assert.Equal([0..0, 10..10], [InSight(0, 9), InSight(210, 900)]);
    }

    [Fact]
    public void ASearchKeepsTheLinesWithTheWord()
    {
        LogLine[] all = [Line(1, "Error: an error"), Line(2, "all is well"), Line(3, "2 ERRORS")];
        Assert.Equal([1, 3], LogLine.With("error", all).Select(line => line.Id));
        Assert.Empty(LogLine.With("warning", all));
        Assert.Same(all, LogLine.With("", all));
    }

    [Fact]
    public void FieldsFollowTheMessage()
    {
        var line = Line(1, "done") with { Fields = [new("status", "200"), new("a", "b")] };
        var shape = Laid(Look with { Width = 1000 }, line).Items[0].Shape;
        Assert.Equal("done  status=200  a=b", shape.Text);
        Assert.Equal([("status=", false), ("200", true), ("a=", false), ("b", true)], shape.Named.Select(one => (shape.Text[one.Part], one.Value)));
        Assert.Equal("done", Laid(Look with { Fields = false }, line).Items[0].Text);
        // A line that is nothing but fields always shows them.
        Assert.Equal("status=200  a=b", Laid(Look with { Fields = false }, line with { Text = "" }).Items[0].Text);
    }

    [Fact]
    public void ALongMessageIsCutAndLeavesRoomForTheMark()
    {
        var long_ = new string('a', 90);
        LogShape Cut(string text, LogLook look) => Laid(look, Line(1, text)).Items[0].Shape;
        Assert.Equal((2, true, 39), (Cut(long_, Look with { Most = 2 }) is var two ? two.Rows.Count : 0, two.Cut, two.Rows[^1].End.Value));
        Assert.Equal((1, true, 19), (Cut(long_, Look with { Wraps = false, Most = 6 }) is var one ? one.Rows.Count : 0, one.Cut, one.Rows[0].End.Value));
        // Without wrapping a row ends where its room does, also within a word.
        Assert.Equal("exactly twenty of i", Cut("exactly twenty of it and more", Look with { Wraps = false }) is var end ? end.Text[end.Rows[0]] : "");
        Assert.Equal((false, 5), (Cut("a\nb\nc\nd\ne", Look with { Most = 5 }) is var fits && fits.Cut, fits.Rows.Count));
        Assert.True(Cut("a\nb\nc", Look with { Most = 2 }).Cut);
        // Ten of the wide ones fit in a row; beside the mark there is room for nine.
        Assert.Equal((true, 9), (Cut(new('构', 90), Look with { Wraps = false }) is var wide && wide.Cut, wide.Rows[0].End.Value));
    }

    /// <summary>Without wrapping all of a message is one row, its fields too. It is copied as it was written.</summary>
    [Fact]
    public void InOneRowALineBreakIsASpace()
    {
        var line = Line(1, "saved\n{\n  \"id\": 1\n}\n\ndone") with { Fields = [new("sql", "select\n  1")] };
        var layout = Laid(Look with { Wraps = false, Width = 1000 }, line);
        var shape = layout.Items[0].Shape;
        Assert.Equal(("saved { \"id\": 1 } done  sql=select 1", 1, false), (shape.Text[shape.Rows[0]], shape.Rows.Count, shape.Cut));
        Assert.Equal(["sql=", "select 1"], shape.Named.Select(one => shape.Text[one.Part]));
        Assert.Equal("saved\n{\n  \"id\": 1\n}\n\ndone  sql=select\n  1", layout.Text(layout.Message(1)));
        Assert.Equal("{ \"id\"", layout.Text(((0, 6), (0, 12))));
        Assert.Equal(line.Text + "  sql=select\n  1", Laid(Look with { Width = 1000 }, line).Items[0].Text);
    }

    [Fact]
    public void WordsBeforeTheMessageHaveTheirColumns()
    {
        var look = Look with { Columns = [new("service", 8), new("replica", 3)], Width = 1000 };
        LogLine Of(long id, string service, string replica, double seconds) => Line(id, "x", seconds) with { Place = $"{service}-{replica}", Cells = [("service", service), ("replica", replica)] };
        var layout = Laid(look, Of(1, "api", "#1", 0), Of(2, "api", "#2", 0.1), Of(3, "api", "#2", 3), Of(4, "web", "#1", 3));
        Assert.Equal([106, 202, 248], layout.ColumnX.Append(layout.TextX));
        Assert.Equal([LogMark.None, LogMark.SameTime | LogMark.SameService, LogMark.SameService | LogMark.SamePlace, LogMark.SameTime], layout.Items.Select(one => one.Mark));
        // On a narrow page they stand above it, and only where they say something new.
        var narrow = Laid(look with { Stacks = true, Width = 402 }, Of(1, "api", "#1", 0), Of(2, "api", "#1", 0.1), Of(3, "api", "#2", 0.2));
        Assert.Equal((true, 1, 10), (narrow.Stacks, narrow.HeadRows, narrow.TextX));
        Assert.Equal([(8, 48, 12, 32), (56, 24, null, 56), (80, 48, 84, 104)], narrow.Items.Select(one => (one.Y, one.Height, narrow.HeadY(one), narrow.RowsY(one))));
        Assert.True(look.Same(look with { Columns = [new("service", 8), new("replica", 3)] }));
    }

    [Fact]
    public void WithLargeLettersANameStandsUnderTheTime()
    {
        var own = new LogLook { Width = 402, Letter = 26, Row = 70, Stacks = true };
        var layout = Laid(own with { Columns = [new("service", 12)] }, Line(1, "ok"));
        Assert.Equal((2, true), (layout.HeadRows, layout.RowsY(layout.Items[0]) >= 2 * layout.Row));
        // A service's own log has only the time above it.
        Assert.Equal((true, 1, 20), Laid(own, Line(1, "ok")) is var alone ? (alone.Stacks, alone.HeadRows, alone.TextX) : default);
        Assert.False(Laid(own with { Letter = 8, Row = 20 }, Line(1, "ok")).Stacks);
    }

    [Fact]
    public void ADayIsSaidWhereItBegins()
    {
        static LogLine On(long id, int day) => new(id, new DateTimeOffset(new DateTime(2026, 3, day, 12, 0, 0, DateTimeKind.Local)), "x");
        var layout = Laid(On(1, 1), On(2, 1), On(3, 2));
        Assert.Equal([true, false, true], layout.Items.Select(one => one.Day != null));
        Assert.Equal((8 + 40 + 2, 24 + 40), (layout.RowsY(layout.Items[0]), layout.Items[0].Height));
        // Of one day alone it is said only where that matters.
        Assert.Null(Laid(On(1, 1)).Items[0].Day);
        Assert.NotNull(Laid(Look with { Dated = true }, On(1, 1)).Items[0].Day);
        Assert.Null(Laid(Look with { Dated = true }, new LogLine(1, DateTimeOffset.Now, "x")).Items[0].Day);
    }
}
