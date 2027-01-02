using System.Net;
using System.Text;
using Servera.Core.Model;

namespace Servera.Core.Tests;

/// <summary>A deployment and its log as they come, over connections that break.</summary>
public class DeploymentStreamTests
{
    private static readonly Guid Id = Guid.NewGuid();

    private static string One(string status, int updated = 0, string more = "") =>
        $$"""{"id":"{{Id}}","status":"{{status}}","createdAt":"2026-03-04T12:00:00Z","updatedAt":"2026-03-04T12:00:{{updated:00}}Z"{{more}}}""";
    private static string Told(string one) => $$"""{"deployment":{{one}},"containers":[]}""";
    private static string News(string one) => $"event: deployment\ndata: {one}\n\n";
    private static string Lines(params int[] seqs) => $"event: logs\ndata: [{string.Join(',', seqs.Select(seq => $$"""{"seq":{{seq}},"ts":"2026-03-04T12:00:00Z","stream":"build","line":"▸ {{seq}}"}"""))}]\n\n";
    private const string End = "event: end\ndata: {}\n\n";

    /// <summary>Gives each question the next answer it has for it, and the last one again and again.</summary>
    private sealed class Server(string[] ones, params string?[] logs) : HttpMessageHandler
    {
        public int Asked, Followed;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var log = request.RequestUri!.AbsolutePath.EndsWith("/logs", StringComparison.Ordinal);
            var says = log ? logs[Math.Min(Followed++, logs.Length - 1)] : ones[Math.Min(Asked++, ones.Length - 1)];
            if (says == null) throw new HttpRequestException("no route");
            return Task.FromResult(int.TryParse(says, out var status) ? new HttpResponseMessage((HttpStatusCode)status) : new(HttpStatusCode.OK) { Content = new StringContent(says, Encoding.UTF8, log ? "text/event-stream" : "application/json") });
        }
    }

    private static async Task<DeploymentStream> Follow(Server server)
    {
        var stream = Make(server);
        await stream.Follow(TestContext.Current.CancellationToken);
        return stream;
    }

    private static DeploymentStream Make(Server server) => new(new(server) { BaseAddress = new("https://servera.example/api/v1/") }, Id, TimeSpan.FromMilliseconds(1));

    [Fact]
    public async Task ItsLinesComeUntilItEnds()
    {
        var server = new Server([Told(One("building"))], Lines(1, 2) + News(One("building", 1)) + Lines(3) + News(One("active", 2)) + End);
        var stream = Make(server);
        var seen = new List<(string?, int)>();
        stream.Changed += () => seen.Add((stream.Deployment?.Status, stream.Lines.Count));
        await stream.Follow(TestContext.Current.CancellationToken);
        Assert.Equal([("building", 0), ("building", 2), ("building", 2), ("building", 3), ("active", 3), ("active", 3)], seen);
        Assert.Equal((true, false, false), (stream.Ended, stream.Failed, stream.Missing));
        Assert.Equal(["1", "2", "3"], stream.Shown.Select(line => line.Text));
    }

    [Fact]
    public async Task AnotherConnectionGoesOnWhereTheLastOneBroke()
    {
        var server = new Server([Told(One("building"))], Lines(1, 2), null, "502", Lines(1, 2) + Lines(3) + News(One("failed", 3)) + End);
        var stream = await Follow(server);
        Assert.Equal((4, "failed"), (server.Followed, stream.Deployment!.Status));
        Assert.Equal([1, 2, 3], stream.Lines.Select(line => line.Seq));
        Assert.Equal((true, false), (stream.Ended, stream.Failed));
    }

    /// <summary>A job writes into one log for months.</summary>
    [Fact]
    public async Task OnlyTheNewestLinesAreKept()
    {
        const int all = DeploymentStream.Most + 3000;
        var began = Told(One("active", 9, ""","buildStartedAt":"2026-03-04T12:00:00Z","liveAt":"2026-03-04T12:00:09Z" """));
        var server = new Server([began], Lines([.. Enumerable.Range(1, 1500)]), Lines([.. Enumerable.Range(1, all)]) + Lines(all + 1) + End);
        var stream = Make(server);
        await stream.Follow(TestContext.Current.CancellationToken);
        await stream.Follow(TestContext.Current.CancellationToken);
        Assert.Equal((DeploymentStream.Most, 3002L, all + 1L), (stream.Lines.Count, stream.Lines[0].Seq, stream.Lines[^1].Seq));
        Assert.Equal(stream.Lines.Select(line => line.Seq), stream.Shown.Select(line => line.Id));
        // What its parts are is in the first ones.
        Assert.Equal(1L, stream.Steps[0].Seq);
    }

    [Fact]
    public async Task OneThatIsOverIsNotAskedForAgain()
    {
        // Without a word that it has ended, as an earlier server or a proxy leaves it.
        var server = new Server([Told(One("active"))], Lines(1));
        var stream = await Follow(server);
        Assert.Equal((1, 1, true), (server.Asked, server.Followed, stream.Ended));
    }

    [Fact]
    public async Task WhatCannotBeReadSaysSo()
    {
        var gone = await Follow(new Server(["404"], Lines(1)));
        Assert.Equal((true, false, null), (gone.Missing, gone.Failed, gone.Deployment));
        Assert.Empty(gone.Lines);

        var server = new Server([null!, Told(One("active"))], null, Lines(1) + End);
        var away = await Follow(server);
        Assert.Equal((false, true, null), (away.Missing, away.Failed, away.Deployment));
        // Asked again, it is there.
        await away.Follow(TestContext.Current.CancellationToken);
        Assert.Equal((false, true, 1), (away.Failed, away.Ended, away.Lines.Count));

        // It is there without its log.
        var silent = await Follow(new Server([Told(One("active"))], "500"));
        Assert.Equal((true, "active"), (silent.Failed, silent.Deployment!.Status));
    }

    [Fact]
    public async Task TheNewestWordOnItCounts()
    {
        const string changes = ""","changes":{"code":false,"settings":[]},"config":{"source":{"type":"image"},"deploy":{"startArgs":["a"]}}""";
        var server = new Server([Told(One("building", 5, changes)), Told(One("active", 9))], News(One("queued", 4)) + News(One("building", 5, changes)) + News(One("deploying", 6)) + News(One("failed", 6)) + End);
        var stream = Make(server);
        var seen = new List<string>();
        stream.Changed += () => seen.Add(stream.Deployment!.Status);
        await stream.Follow(TestContext.Current.CancellationToken);
        // The older word is not taken, and the same one again is no news.
        Assert.Equal(["building", "deploying", "failed", "failed"], seen);
        // What it changed is not told along with its log.
        Assert.False(stream.Deployment!.Changes!.Code);
        await stream.Refresh(TestContext.Current.CancellationToken);
        Assert.Equal("active", stream.Deployment.Status);
    }

    [Fact]
    public async Task ItCanBeLeft()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var stream = Make(new Server([Told(One("building"))], Lines(1)));
        var asked = 0;
        stream.Changed += () => { if (++asked == 2) stop.Cancel(); };
        await stream.Follow(stop.Token);
        Assert.Equal((false, false), (stream.Ended, stream.Failed));
    }

    /// <summary>The demo's logs end at once.</summary>
    [Fact]
    public async Task TheDemoHasThemToo()
    {
        var client = new HttpClient(new DemoHandler(new(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "demo.json"))))) { BaseAddress = new(Demo.Address, "/api/v1/") };
        var stream = new DeploymentStream(client, Guid.Parse("01A28361-59C3-7180-A74D-B812B96D1335"));
        await stream.Follow(TestContext.Current.CancellationToken);
        Assert.Equal((true, "active", 5), (stream.Ended, stream.Deployment!.Status, stream.Lines.Count));
    }
}
