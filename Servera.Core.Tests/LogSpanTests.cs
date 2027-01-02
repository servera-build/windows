using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>What a log covers, in words and as it is chosen, and the round times of it.</summary>
public class LogSpanTests
{
    private static readonly DateTimeOffset Now = On(22, 15);

    private static DateTimeOffset On(int day, int hour, int minute = 0, int second = 0) => new(new DateTime(2026, 12, day, hour, minute, second, DateTimeKind.Local));

    private static string Iso(int day, int hour, int minute = 0, int second = 0) => LogSpan.Text(On(day, hour, minute, second));

    [Theory]
    [InlineData("1h", "Last hour")]
    [InlineData("6h", "Last 6 hours")]
    [InlineData("24h", "Last 24 hours")]
    [InlineData("168h", "Last 7 days")]
    [InlineData("15m", "Last 15 minutes")]
    [InlineData("1m", "Last minute")]
    [InlineData("3h", "Last 3 hours")]
    [InlineData("720h", "Last 30 days")]
    public void ASpanBackFromNowHasItsWords(string from, string name) => Assert.Equal(name, new LogSpan(from).Name(Now));

    [Fact]
    public void BetweenTwoTimesItSaysOnlyWhatIsNeeded()
    {
        string Name(string from, string? until = null) => new LogSpan(from, until).Name(Now);
        Assert.Equal("14:02 – 14:31", Name(Iso(22, 14, 2), Iso(22, 14, 31)));
        Assert.Equal("14:02:05 – 14:03:00", Name(Iso(22, 14, 2, 5), Iso(22, 14, 3)));
        Assert.Equal("20 Dec, 14:02 – 14:31", Name(Iso(20, 14, 2), Iso(20, 14, 31)));
        Assert.Equal("20 Dec, 23:50 – 21 Dec, 00:10", Name(Iso(20, 23, 50), Iso(21, 0, 10)));
        Assert.Equal("20 Dec, 09:30 – 21 Dec, 24:00", Name(Iso(20, 9, 30), Iso(22, 0)));
        Assert.Equal("21 Dec, 22:00 – 24:00", Name(Iso(21, 22), Iso(22, 0)));
        Assert.Equal(("20 Dec", "18 Dec – 20 Dec"), (Name(Iso(20, 0), Iso(21, 0)), Name(Iso(18, 0), Iso(21, 0))));
        Assert.Equal(("Since 09:00", "Since 20 Dec, 09:00"), (Name(Iso(22, 9)), Name(Iso(20, 9))));
    }

    [Fact]
    public void TheMenuListsTheSpanThatIsShownOnce()
    {
        static string[] Names(string from) => [.. new LogSpan(from).Offered.Select(one => one.Name)];
        string[] usual = ["Last hour", "Last 6 hours", "Last 24 hours", "Last 7 days"];
        Assert.All(["24h", "60m", Iso(22, 1)], from => Assert.Equal(usual, Names(from)));
        Assert.Equal(("Last 30 days", "Last 3 hours"), (Names("720h")[^1], Names("3h")[1]));
    }

    [Fact]
    public void AnAddressSaysASpanOrNothing()
    {
        Assert.Equal((new("6h"), new("48h")), (LogSpan.Of("6h", null), LogSpan.Of("2d", null)));
        Assert.Equal(new(Iso(22, 9), Iso(22, 10)), LogSpan.Of(Iso(22, 9), Iso(22, 10)));
        Assert.Equal(new(Iso(22, 9)), LogSpan.Of(Iso(22, 9), Iso(22, 8)));
        Assert.All(["", "soon", null, "d", "99999999999h"], from => Assert.Null(LogSpan.Of(from, null)));
        // Nothing is kept for that long, and nothing was written yet.
        Assert.All(["999999999h", "3661d", "87841h", "0001-01-01T00:00:00Z", "2016-12-01T00:00:00Z", "9999-12-31T23:59:59Z"], from => Assert.Null(LogSpan.Of(from, null, Now)));
        Assert.Equal(new("87840h"), LogSpan.Of("3660d", null, Now));
        Assert.Equal(new(Iso(22, 9)), LogSpan.Of(Iso(22, 9), "9999-12-31T23:59:59Z", Now));
        Assert.Equal(new(Iso(22, 9), "2027-12-31T00:00:00Z"), LogSpan.Of(Iso(22, 9), "2027-12-31T00:00:00Z", Now));
    }

    [Fact]
    public void ItCoversWhatLiesInIt()
    {
        Assert.True(new LogSpan("1h").Covers(On(22, 14, 30), Now));
        Assert.False(new LogSpan("1h").Covers(On(22, 13, 59), Now));
        Assert.False(new LogSpan(Iso(22, 9), Iso(22, 10)).Covers(On(22, 10), Now));
        Assert.True(new LogSpan(Iso(22, 9)).Covers(On(22, 10), Now));
    }

    [Fact]
    public void ATimeIsReadTheWaysPeopleWriteIt()
    {
        Assert.Equal([545, 545, 545, 545, 540, 1440, 870], new[] { "9:05", "09:05", "0905", "9.05", "9", "24:00", " 14:30 " }.Select(LogSpan.Clock));
        Assert.All(["", "25:00", "9:75", "24:01", "noon", "9:5"], text => Assert.Null(LogSpan.Clock(text)));
        Assert.Equal((On(21, 9, 5), On(22, 0)), (LogSpan.At(545, new(2026, 12, 21, 18, 0, 0)), LogSpan.At(1440, new(2026, 12, 21, 18, 0, 0))));
    }

    // MARK: A span that is chosen

    private static LogSpanChoice Chosen(string from, string? until = null) => new(new(from, until), Now);

    private static DateTime Day(int day) => new(2026, 12, day);

    [Fact]
    public void TheFirstDayIsTakenWholeAndALaterOneEndsTheSpan()
    {
        var choice = Chosen("1h");
        Assert.Equal((On(22, 14), Now, Day(22), Day(22)), (choice.From, choice.Until, choice.First, choice.Last));
        // What ends now goes on with the time.
        Assert.Equal(new(Iso(22, 14)), choice.Span);
        choice.Take(Day(18));
        Assert.Equal(new(Iso(18, 0), Iso(19, 0)), choice.Span);
        choice.Take(Day(20));
        Assert.Equal((new(Iso(18, 0), Iso(21, 0)), Day(18), Day(20)), (choice.Span, choice.First, choice.Last));
        // Then it begins again. One before the first does too.
        choice.Take(Day(19));
        Assert.Equal(new(Iso(19, 0), Iso(20, 0)), choice.Span);
        choice.Take(Day(17));
        Assert.Equal(new(Iso(17, 0), Iso(18, 0)), choice.Span);
        // The same day twice is a whole one, and the next begins again.
        choice.Take(Day(17));
        Assert.Equal(new(Iso(17, 0), Iso(18, 0)), choice.Span);
        choice.Take(Day(20));
        Assert.Equal(new(Iso(20, 0), Iso(21, 0)), choice.Span);
        choice.Take(Day(17));
        // Today is not over.
        choice.Take(Day(22));
        Assert.Equal(new(Iso(17, 0)), choice.Span);
    }

    [Fact]
    public void ItBeginsOnAWholeMinuteAndKeepsWhatWasChosen()
    {
        Assert.Equal(On(22, 13, 59), new LogSpanChoice(new("1h"), On(22, 14, 59, 30)).From);
        var choice = Chosen(Iso(20, 9, 30, 5), Iso(22, 0));
        Assert.Equal((On(20, 9, 30, 5), Day(20), Day(21)), (choice.From, choice.First, choice.Last));
    }

    /// <summary>"09:30" and "24:00", a letter at a time: what is read on the way there changes no day.</summary>
    [Fact]
    public void ItsDaysStayWhileATimeIsTyped()
    {
        var choice = Chosen(Iso(18, 12), Iso(20, 12));
        foreach (var text in new[] { "0", "09", "09:30" }) if (LogSpan.Clock(text) is { } minute) choice.End(minute);
        Assert.Equal((On(20, 9, 30), Day(20), true), (choice.Until, choice.Last, choice.Fits));
        foreach (var text in new[] { "2", "24", "24:00" }) if (LogSpan.Clock(text) is { } minute) choice.Begin(minute);
        Assert.Equal((On(19, 0), Day(18)), (choice.From, choice.First));
        choice.Take(Day(18));
        choice.End(0);
        Assert.False(choice.Fits);
    }

    // MARK: Round times

    private static string[] Names(DateTimeOffset from, DateTimeOffset until, int most) => new TimeTicks(from, until, most) is var ticks ? [.. ticks.At.Select(ticks.Name)] : [];

    [Fact]
    public void TheyStandOnTheMinuteTheQuarterTheHourAndTheDay()
    {
        Assert.Equal(["14:10", "14:20", "14:30", "14:40", "14:50", "15:00"], Names(On(22, 14, 3), On(22, 15, 3), 6));
        Assert.Equal(["10:00", "12:00", "14:00"], Names(On(22, 9, 10), On(22, 15, 10), 4));
        Assert.Equal(["14:02:15", "14:02:30", "14:02:45"], Names(On(22, 14, 2, 5), On(22, 14, 2, 50), 4));
        Assert.Equal(["18:00", "22 Dec", "06:00", "12:00"], Names(On(21, 15), On(22, 15), 5));
        Assert.Equal(["16 Dec", "17 Dec", "18 Dec", "19 Dec", "20 Dec", "21 Dec", "22 Dec"], Names(On(15, 15), On(22, 15), 8));
        Assert.Equal(["17 Dec", "19 Dec", "21 Dec"], Names(On(15, 15), On(22, 15), 3));
        Assert.Equal(["12 Dec", "16 Dec", "20 Dec"], Names(On(8, 15), On(22, 15), 3));
        // The noons between many days say nothing.
        Assert.Equal(7, Names(On(15, 15), On(22, 15), 16).Length);
        Assert.Equal(["21 Dec", "12:00", "22 Dec", "12:00"], Names(On(20, 15), On(22, 15), 5));
    }

    [Fact]
    public void TheyStandUnderTheirMomentAndInsideTheAxis()
    {
        static string[] Marks(DateTimeOffset from, DateTimeOffset until, double width, double room = 0) => [.. TimeTicks.Marks(from, until, width, name => name.Length * 6.6, room).Select(one => $"{one.Name} {Math.Floor(one.X + 0.5)}")];
        Assert.Equal(["07:15 60", "07:30 150", "07:45 240", "08:00 330"], Marks(On(22, 7, 5), On(22, 8, 5), 360));
        Assert.Equal(["09:00", "12:00", "15:00", "18:00", "21:00", "22 Dec", "03:00", "06:00"], Marks(On(21, 8, 5), On(22, 8, 5), 2100).Select(one => one[..one.LastIndexOf(' ')]));
        // One at an end moves inside; before a chart there is room for the first.
        Assert.Equal(["07:00 17", "07:30 180", "08:00 344"], Marks(On(22, 7), On(22, 8), 360));
        Assert.Equal("07:00 0", Marks(On(22, 7), On(22, 8), 360, 52)[0]);
        // One that would then touch the next makes way for it.
        Assert.Equal(["14:02:15 85", "14:02:30 171", "14:02:45 256"], Marks(On(22, 14, 2), On(22, 14, 2, 59), 336));
        Assert.Empty(Marks(On(22, 7), On(22, 7), 360).Concat(Marks(On(22, 7), On(22, 8), 0)));
    }
}
