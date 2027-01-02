using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>The lines of one search, as someone reads them while more are written.</summary>
public class LogFeedTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1), Minute = TimeSpan.FromMinutes(1), Hour = TimeSpan.FromHours(1);

    /// <summary>The lines as a server has them: pages of a span, by cursor.</summary>
    private sealed class Store(Clock clock, List<LogRecord> lines) : ILogSource
    {
        public List<LogRecord> Lines => lines;
        public int Asked { get; private set; }
        public bool Down { get; set; }
        public bool Refuses { get; set; }
        /// <summary>Answers from this one on take five seconds.</summary>
        public int SlowFrom { get; set; } = int.MaxValue;

        public async Task<LogPage> Page(string q, LogSpan span, string? before = null, string? after = null, int limit = 300, CancellationToken stop = default)
        {
            Asked++;
            if (Down) throw new LogUnread("gone");
            if (Refuses) throw new LogUnread("not like that", refused: true);
            static long Id(string cursor) => long.Parse(cursor.Split('_')[1], System.Globalization.CultureInfo.InvariantCulture);
            var found = lines.Where(one => span.Covers(one.At, clock.At) && one.Message.Contains(q, StringComparison.Ordinal) && (before == null || one.Id < Id(before)) && (after == null || one.Id > Id(after))).ToArray();
            var page = after != null ? found.Take(limit) : found.TakeLast(limit);
            var answer = new LogPage([.. page], found.Length > limit);
            if (Asked >= SlowFrom) await Task.Delay(TimeSpan.FromSeconds(5), clock, stop);
            return answer;
        }

        public Task<LogPage?> Around(long line, int count, CancellationToken stop = default) => Task.FromResult(lines.FirstOrDefault(one => one.Id == line) is { } found ? new LogPage([found]) : null);

        public void Write(int count) { for (var i = 0; i < count; i++) lines.Add(Record(lines.Count == 0 ? 1 : lines[^1].Id + 1, clock.At)); }
    }

    private static LogRecord Record(long id, DateTimeOffset at) => new(id, LogSpan.Text(at), at, null, "api", "", "", "stdout", "info", $"line {id}", []);

    /// <summary>So many lines, the last of them so long before now, so far apart.</summary>
    private static List<LogRecord> Written(int count, TimeSpan apart, TimeSpan last = default) => [.. Enumerable.Range(0, count).Select(i => Record(i + 1, Now - last - (count - 1 - i) * apart))];

    private readonly Clock _clock = new(Now);

    private (LogFeed Feed, Store Store) Open(List<LogRecord> lines, string q = "", LogSpan? span = null, long? at = null, int slowFrom = int.MaxValue, bool down = false)
    {
        var store = new Store(_clock, lines) { SlowFrom = slowFrom, Down = down };
        var feed = new LogFeed(store, q, span, at, _clock);
        _clock.Do(() => _ = feed.Run());
        return (feed, store);
    }

    private void Do(Func<Task> what) => _clock.Do(() => _ = what());

    private static long[] Ids(LogFeed feed)
    {
        Assert.Equal(feed.Records.Select(one => one.Id), feed.Lines.Select(one => one.Id));
        return [.. feed.Records.Select(one => one.Id)];
    }

    private static long[] Range(int from, int to) => [.. Enumerable.Range(from, to - from + 1).Select(i => (long)i)];

    [Fact]
    public void ItShowsTheLastHourOfABusyPlace()
    {
        var (feed, _) = Open(Written(1000, 2 * Second));
        Assert.Equal((LogStatus.Ready, new("1h"), true, false), (feed.Status, feed.Span, feed.HasOlder, feed.HasNewer));
        Assert.Equal(Range(701, 1000), Ids(feed));
    }

    [Fact]
    public void ItLooksFurtherBackInAQuietOneAndNamesTheShortestSpanThatHoldsItsLines()
    {
        var (feed, _) = Open(Written(12, 5 * Hour));
        Assert.Equal((new("168h"), false, 12), (feed.Span, feed.HasOlder, Ids(feed).Length));
        (feed, _) = Open(Written(12, Minute));
        Assert.Equal((new("1h"), false, 12), (feed.Span, feed.HasOlder, Ids(feed).Length));
    }

    [Fact]
    public void ItShowsWhatItHasWhileItLooksFurther()
    {
        var (feed, store) = Open(Written(12, 5 * Hour), slowFrom: 2);
        Assert.Equal(LogStatus.Loading, feed.Status);
        _clock.Later(0.5);
        Assert.Equal((LogStatus.Ready, new("1h"), true), (feed.Status, feed.Span, feed.HasOlder));
        Assert.Equal([12], Ids(feed));
        // The list asks for more at once; it is on its way already.
        Do(feed.Older);
        _clock.Later(5);
        Assert.Equal(Range(8, 12), Ids(feed));
        Assert.Equal(3, store.Asked);
        _clock.Later(5);
        Assert.Equal(12, Ids(feed).Length);
        _clock.Later(5);
        Assert.Equal((new("168h"), false), (feed.Span, feed.HasOlder));
    }

    [Fact]
    public void ItKeepsWhatItHasWhenLookingFurtherFails()
    {
        var (feed, store) = Open(Written(12, 5 * Hour), slowFrom: 2);
        _clock.Later(0.5);
        store.Down = true;
        _clock.Later(5);
        Assert.Equal((LogStatus.Ready, true), (feed.Status, feed.HasOlder));
        Assert.Equal(Range(8, 12), Ids(feed));
    }

    [Fact]
    public void ItKeepsToTheSpanSomeoneChose()
    {
        var (feed, store) = Open(Written(12, 5 * Hour), span: new("6h"));
        Assert.Equal((new("6h"), false), (feed.Span, feed.HasOlder));
        Assert.Equal([11, 12], Ids(feed));
        Do(feed.Older);
        Assert.Equal(1, store.Asked);
    }

    [Fact]
    public void ItGoesFurtherBackThanTheHourItBeganWithAsTheReaderDoes()
    {
        var (feed, _) = Open(Written(400, 15 * Second));
        Assert.Equal(new("1h"), feed.Span);
        for (var i = 0; i < 5 && feed.HasOlder; i++) Do(feed.Older);
        // All of them were written within a day.
        Assert.Equal((new("24h"), false), (feed.Span, feed.HasOlder));
        Assert.Equal(Range(1, 400), Ids(feed));
    }

    [Fact]
    public void ItFindsWhatWasWrittenBeforeALongSilence()
    {
        var (feed, _) = Open([Record(1, Now - 120 * Hour), Record(2, Now - 12 * Hour), .. Enumerable.Range(3, 100).Select(i => Record(i, Now - (102 - i) * Second))]);
        Assert.Equal(Range(3, 102), Ids(feed));
        Do(feed.Older);
        Assert.Equal((2, true), (Ids(feed)[0], feed.HasOlder));
        Do(feed.Older);
        Assert.Equal((1, new("168h")), (Ids(feed)[0], feed.Span));
    }

    [Fact]
    public void ItFollowsWhatIsWrittenAndStartsByItselfWhereNothingWas()
    {
        var (feed, store) = Open([]);
        // It says how far it has looked.
        Assert.Equal((LogStatus.Ready, 0, new("720h"), false), (feed.Status, Ids(feed).Length, feed.Span, feed.HasOlder));
        store.Write(1);
        _clock.Later(2.1);
        Assert.Equal([1], Ids(feed));
        Assert.Equal(new("1h"), feed.Span);
        store.Write(1);
        _clock.Later(2.1);
        Assert.Equal([1, 2], Ids(feed));
    }

    [Fact]
    public void ItIsQuietWhereNothingChanges()
    {
        var (feed, _) = Open(Written(100, Second));
        var changed = 0;
        feed.Changed += () => changed++;
        _clock.Later(20);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void ItDoesNotFollowASpanThatHasEnded()
    {
        var (feed, store) = Open(Written(100, Second, Hour), span: new(Now - 2 * Hour, Now - Hour / 2));
        _clock.Later(10);
        Assert.Equal((1, 100), (store.Asked, Ids(feed).Length));
    }

    [Fact]
    public void ItLetsTheOldestGoWhileFollowingAndNothingWhileSomeoneReads()
    {
        var (feed, store) = Open(Written(300, Second / 100));
        void Write(int times) { for (var i = 0; i < times; i++) { store.Write(500); _clock.Later(2); } }
        Write(12);
        Assert.InRange(Ids(feed).Length, 5000, 6000);
        Assert.Equal((true, store.Lines[^1].Id), (feed.HasOlder, Ids(feed)[^1]));
        feed.Reading(true);
        var first = Ids(feed)[0];
        Write(8);
        Assert.Equal(first, Ids(feed)[0]);
        // It waits for a reader who is far behind, then goes on where they are.
        Assert.True(feed.HasNewer);
        var behind = Ids(feed)[^1];
        Assert.True(behind < store.Lines[^1].Id);
        Do(feed.Newer);
        Assert.Equal(behind + 500, Ids(feed)[^1]);
    }

    [Fact]
    public void ItGoesToTheEndWhenTooMuchWasWrittenToReadItAll()
    {
        var (feed, store) = Open(Written(300, Second / 100));
        store.Write(5000);
        _clock.Later(2.1);
        Assert.Equal(Range(5001, 5300), Ids(feed));
        // Someone who reads further up stays where they are.
        feed.Reading(true);
        store.Write(5000);
        _clock.Later(2.1);
        Assert.Equal((5001, true), (Ids(feed)[0], feed.HasNewer));
    }

    [Fact]
    public void ItOpensAtALineWithWhatIsAroundIt()
    {
        var (feed, _) = Open(Written(2000, 2 * Second), at: 700);
        Assert.Equal((true, true, 700), (feed.HasOlder, feed.HasNewer, feed.Start));
        Assert.Equal(Range(401, 1000), Ids(feed));
        Do(feed.Newer);
        Assert.Equal(1500, Ids(feed)[^1]);
        // The hour before the line, which is of 11:16:40, and everything since.
        Assert.Equal(new("2026-03-04T10:16:00.000Z"), feed.Span);
    }

    [Fact]
    public void ItGoesOnToTheNewestLineFromTheOneItBeganAt()
    {
        var (feed, store) = Open(Written(60, Minute), at: 10);
        Assert.Equal(60, Ids(feed).Length);
        store.Write(1);
        _clock.Later(2.1);
        Assert.Equal(61, Ids(feed)[^1]);
    }

    [Fact]
    public void ItOpensWhereALineIsThatTheSearchDoesNotFind()
    {
        var (feed, _) = Open(Written(2000, 2 * Second), q: "line 1", at: 700);
        // 1, 10 to 19, 100 to 199, then from 1000 on.
        Assert.DoesNotContain(700, Ids(feed));
        Assert.Equal(199, feed.Start);
        Assert.Contains(1000, Ids(feed));
    }

    [Fact]
    public void ItLeavesAChosenSpanThatDoesNotHoldTheLine()
    {
        var (feed, _) = Open(Written(2000, 2 * Second), span: new("1h"), at: 100);
        Assert.Contains(100, Ids(feed));
        Assert.NotEqual(new("1h"), feed.Span);
        Do(feed.Newest);
        Assert.Equal((new("1h"), 2000), (feed.Span, Ids(feed)[^1]));
        // One that is no longer kept leads to the end.
        Assert.Equal(1000, Ids(Open(Written(1000, 2 * Second), at: 99_999).Feed)[^1]);
    }

    [Fact]
    public void ItSaysWhenTheServerIsGoneAndWhenItIsBack()
    {
        var (feed, store) = Open(Written(100, Second));
        store.Down = true;
        _clock.Later(2.1);
        Assert.False(feed.Lost);
        _clock.Later(2);
        Assert.Equal((true, LogStatus.Ready), (feed.Lost, feed.Status));
        store.Down = false;
        _clock.Later(2);
        Assert.False(feed.Lost);
    }

    /// <summary>The newest lines are wanted, and the lines on display stay until they are here.</summary>
    [Fact]
    public void ItTriesForTheNewestLinesUntilItHasThem()
    {
        foreach (var span in new[] { null, new LogSpan(Now - 2 * Hour, Now + Hour) })
        {
            var (feed, store) = Open(Written(2000, 2 * Second), span: span, at: 700);
            feed.Reading(true);
            store.Down = true;
            Do(feed.Newest);
            feed.Reading(false);
            Assert.Equal((LogStatus.Ready, true, 600), (feed.Status, feed.Lost, Ids(feed).Length));
            var (changed, asked) = (0, store.Asked);
            feed.Changed += () => changed++;
            // The list comes close to its end, and is told nothing it knows.
            Do(feed.Newer);
            _clock.Later(4.1);
            Assert.Equal((0, asked + 2), (changed, store.Asked));
            store.Down = false;
            _clock.Later(2);
            Assert.Equal((false, false, 1), (feed.Lost, feed.HasNewer, changed));
            Assert.Equal(Range(1701, 2000), Ids(feed));
        }
    }

    [Fact]
    public void WhoReadsOnBeforeTheNewestLinesAreHereStaysWhereTheyAre()
    {
        var (feed, store) = Open(Written(2000, 2 * Second), at: 700);
        store.SlowFrom = 0;
        Do(feed.Newest);
        feed.Reading(false);
        _clock.Later(1);
        // What is asked meanwhile would be added to other lines than it was asked for.
        var asked = store.Asked;
        Do(feed.Older);
        Do(feed.Newer);
        Assert.Equal(asked, store.Asked);
        feed.Reading(true);
        _clock.Later(5);
        Assert.Equal(Range(401, 1000), Ids(feed));
        store.SlowFrom = int.MaxValue;
        Do(feed.Older);
        Do(feed.Newer);
        Assert.Equal(Range(101, 1500), Ids(feed));
    }

    /// <summary>Also where nothing is asked by itself, because the end of the span is over or the reader is far behind.</summary>
    [Fact]
    public void ItAsksUntilTheServerIsBack()
    {
        foreach (var span in new[] { null, new LogSpan(Now - 2 * Hour, Now + Hour) })
        {
            var (feed, store) = Open(Written(2000, 2 * Second), span: span, at: 700);
            feed.Reading(true);
            store.Down = true;
            Do(feed.Newer);
            Do(feed.Newer);
            Assert.True(feed.Lost);
            store.Down = false;
            _clock.Later(2.1);
            Assert.Equal((false, 1500), (feed.Lost, Ids(feed)[^1]));
            var asked = store.Asked;
            _clock.Later(10);
            Assert.Equal(asked, store.Asked);
        }
    }

    [Fact]
    public void ItTriesAgainWhenAsked()
    {
        var (feed, store) = Open(Written(100, Second), down: true);
        Assert.Equal((LogStatus.Failed, ("gone", false)), (feed.Status, feed.Failure));
        // Without a line on display there is nothing to keep.
        Do(feed.Newest);
        _clock.Later(5);
        Assert.Equal((LogStatus.Failed, false), (feed.Status, feed.Lost));
        store.Down = false;
        Do(feed.Retry);
        Assert.Equal((LogStatus.Ready, 100), (feed.Status, Ids(feed).Length));
    }

    [Fact]
    public void ItsFirstLinesComeWhateverTheReaderDoes()
    {
        var (feed, _) = Open(Written(100, Second), slowFrom: 1);
        feed.Reading(true);
        _clock.Later(30);
        Assert.Equal((LogStatus.Ready, 100), (feed.Status, Ids(feed).Length));
    }

    [Fact]
    public void ItKnowsASearchThatIsRefusedFromARefusalWithoutOne()
    {
        foreach (var (q, searched) in new[] { ("@level:", true), ("", false) })
        {
            var (feed, store) = Open(Written(100, Second), q, down: true);
            Assert.Equal(("gone", false), feed.Failure);
            (store.Down, store.Refuses) = (false, true);
            Do(feed.Retry);
            Assert.Equal(("not like that", searched), feed.Failure);
        }
    }

    [Fact]
    public void ItSaysNothingMoreOnceNobodyShowsIt()
    {
        var (feed, store) = Open(Written(12, 5 * Hour), slowFrom: 2);
        var changed = 0;
        feed.Changed += () => changed++;
        _clock.Do(feed.Stop);
        _clock.Later(60);
        Assert.Equal((0, 2), (changed, store.Asked));
    }
}
