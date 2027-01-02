namespace Servera.Core.Tests;

public class FormatTests
{
    [Fact]
    public void WritesNumbersAsTheOtherAppsDo()
    {
        var format = Shared.Words.GetProperty("format");
        foreach (var one in format.GetProperty("bytes").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Bytes(one.GetProperty("bytes").GetDouble()));
        foreach (var one in format.GetProperty("percent").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Percent(one.GetProperty("value").GetDouble()));
        foreach (var one in format.GetProperty("latency").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Latency(one.GetProperty("ms").GetDouble()));
        foreach (var one in format.GetProperty("duration").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Duration(TimeSpan.FromMilliseconds(one.GetProperty("ms").GetInt64())));
        foreach (var one in format.GetProperty("count").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Count(one.GetProperty("value").GetInt64()));
        var now = DateTimeOffset.UtcNow;
        foreach (var one in format.GetProperty("ago").EnumerateArray()) Assert.Equal(one.GetProperty("text").GetString(), Format.Ago(now.AddSeconds(-one.GetProperty("seconds").GetInt64()), now));
    }

    [Fact]
    public void WhatIsAheadIsRoundedAndWhatRunsIsCounted()
    {
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        foreach (var (minutes, text) in new[] { (0.4, "just now"), (0.6, "in 1 min"), (59, "in 59 min"), (90, "in 2 hr"), (25 * 60, "tomorrow"), (3 * 24 * 60, "in 3 days") }) Assert.Equal(text, Format.Ago(now.AddMinutes(minutes), now));
        foreach (var (seconds, text) in new[] { (-5, "0:00"), (7, "0:07"), (750, "12:30"), (3723, "1:02:03"), (90000, "25:00:00") }) Assert.Equal(text, Format.Stopwatch(TimeSpan.FromSeconds(seconds)));
        foreach (var (rate, text) in new[] { (0, "0/min"), (0.04, "<0.1/min"), (0.4, "0.4/min"), (12.4, "12/min"), (1234.5, "1,235/min"), (double.NaN, "—") }) Assert.Equal(text, Format.PerMinute(rate));
        Assert.Equal(["1 day", "2 days"], new long[] { 1, 2 }.Select(n => Format.Plural(n, "day")));
    }

    /// <summary>A project may be called what no file can be.</summary>
    [Theory]
    [InlineData("shop-2026-12-22", "shop-2026-12-22")]
    [InlineData("müşteri 店 (1)", "müşteri 店 (1)")]
    [InlineData("a/b\\c: what? <all> \"of\" it|*\t", "a-b-c- what- -all- -of- it---")]
    [InlineData("shop. .", "shop")]
    public void AFileHasANameThatWindowsTakes(string name, string file) => Assert.Equal(file, Format.FileName(name));
}
