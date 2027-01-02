using Servera.Core.Log;

namespace Servera.Core.Tests;

/// <summary>The requests of a service, as someone reads them while more are answered.</summary>
public class RequestFeedTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);

    /// <summary>What the edges remember, the newest first.</summary>
    private sealed class Edge : IRequestSource
    {
        public List<EdgeRequest> Kept { get; } = [];
        public List<(int Limit, DateTimeOffset? Since)> Asked { get; } = [];
        public bool Down { get; set; }
        public int Silent { get; set; }

        public Task<RequestPage> Page(int limit, DateTimeOffset? since = null, CancellationToken stop = default)
        {
            Asked.Add((limit, since));
            return Down ? Task.FromException<RequestPage>(new LogUnread("gone")) : Task.FromResult(new RequestPage([.. Kept.Where(one => since == null || one.At >= since).Take(limit)], Silent));
        }

        /// <summary>So many more, a second apart, the last of them so long before now.</summary>
        public void Answer(int count, double ago = 0, string path = "/")
        {
            for (var i = count - 1; i >= 0; i--)
            {
                var at = Now.AddSeconds(-ago - i);
                Kept.Add(EdgeRequestTests.Read(EdgeRequestTests.Told(0))[0] with { Key = $"{path}{at.ToUnixTimeSeconds()}", At = at, Path = path });
            }
            Kept.Sort((a, b) => b.At.CompareTo(a.At));
        }
    }

    private readonly Clock _clock = new(Now);
    private readonly Edge _edge = new();
    private int _changed;

    private RequestFeed Open(bool far = false)
    {
        var feed = new RequestFeed(_edge, far, _clock);
        feed.Changed += () => _changed++;
        _clock.Do(() => _ = feed.Run());
        return feed;
    }

    private static double[] Ago(RequestFeed feed) => [.. feed.All!.Select(one => (Now - one.Request.At).TotalSeconds)];

    [Fact]
    public void EachIsThereOnceTheNewestAtTheEnd()
    {
        _edge.Answer(3, ago: 10);
        var feed = Open();
        Assert.Equal([12, 11, 10], Ago(feed));
        Assert.Equal((RequestFeed.First, null), _edge.Asked[0]);
        _edge.Answer(2, ago: 5);
        _clock.Later(3);
        Assert.Equal([12, 11, 10, 6, 5], Ago(feed));
        // Only new ones are asked for, with a little of what is known.
        Assert.Equal((RequestFeed.Kept, Now.AddSeconds(-15)), _edge.Asked[1]);
        Assert.Equal([1, 2, 3, 4, 5], feed.All!.Select(one => one.Line.Id));
        Assert.Equal(2, _changed);
        // Nothing new, nothing to draw.
        var all = feed.All;
        _clock.Later(9);
        Assert.Equal((2, 5), (_changed, _edge.Asked.Count));
        Assert.Same(all, feed.All);
    }

    [Fact]
    public void ItStandsByItsTimeWhenAServerAnswersLate()
    {
        _edge.Answer(1, ago: 9);
        _edge.Answer(1, ago: 4);
        var feed = Open();
        _edge.Answer(1, ago: 6, path: "/late");
        _clock.Later(3);
        Assert.Equal([9, 6, 4], Ago(feed));
        // Its line keeps a number of its own.
        Assert.Equal([1, 3, 2], feed.All!.Select(one => one.Line.Id));
    }

    [Fact]
    public void OlderOnesAreReadWhenSomeoneComesThatFar()
    {
        _edge.Answer(3000);
        var feed = Open();
        Assert.Equal((1000, true), (feed.All!.Count, feed.More));
        // New ones say nothing about older ones.
        _clock.Later(3);
        Assert.True(feed.More);
        _clock.Do(() => _ = feed.Older());
        Assert.Equal((3000, false), (feed.All!.Count, feed.More));
        Assert.Equal(2999, Ago(feed)[0]);
        _clock.Later(3);
        Assert.False(feed.More);
        var asked = _edge.Asked.Count;
        _clock.Do(() => _ = feed.Older());
        Assert.Equal(asked, _edge.Asked.Count);
    }

    [Fact]
    public void OneThatIsLookedForMayBeAnyOfAllThatAreKept()
    {
        _edge.Answer(6000);
        var feed = Open(far: true);
        Assert.Equal((RequestFeed.Kept, false), (feed.All!.Count, feed.More));
        // The oldest go as new ones come.
        _clock.Later(3);
        _edge.Answer(2, ago: -2);
        _clock.Later(3);
        Assert.Equal((RequestFeed.Kept, 4997), (feed.All!.Count, Ago(feed)[0]));
    }

    [Fact]
    public void ItSaysWhenNobodyAnswersAndWhenSomeoneDoesAgain()
    {
        _edge.Down = true;
        var feed = Open();
        Assert.Equal((null, "gone", false), (feed.All, feed.Failure, feed.Lost));
        (_edge.Down, _edge.Silent) = (false, 1);
        _clock.Do(() => _ = feed.Retry());
        Assert.Equal((0, null, 1), (feed.All!.Count, feed.Failure, feed.Silent));
        _edge.Down = true;
        _clock.Later(3);
        // What was read stays.
        Assert.Equal((0, null, true), (feed.All.Count, feed.Failure, feed.Lost));
        (_edge.Down, _edge.Silent) = (false, 0);
        _edge.Answer(1);
        _clock.Later(3);
        Assert.Equal((1, false, 0), (feed.All.Count, feed.Lost, feed.Silent));
        // While there was none, the first are still to come.
        Assert.Null(_edge.Asked[^1].Since);
    }

    [Fact]
    public void ItSaysNothingMoreOnceNobodyShowsIt()
    {
        var feed = Open();
        _clock.Do(feed.Stop);
        _edge.Answer(1);
        _clock.Later(30);
        Assert.Equal((1, 1), (_changed, _edge.Asked.Count));
    }
}
