using System.Text.Json;
using Servera.Core.Frame;
using Servera.Core.Log;
using Servera.Core.Map;
using Servera.Core.Model;

namespace Servera.Core.Tests;

/// <summary>What a service's page says about it.</summary>
public class ServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static CanvasService Item(string rest = "", string service = """ "kind":"app" """) => JsonSerializer.Deserialize(
        $$"""{"service":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d2","name":"Api",{{service}}}{{(rest.Length > 0 ? $",{rest}" : "")}}}""", Answers.Default.CanvasService)!;

    [Fact]
    public void WhatAServiceIsSaysItsPlaces()
    {
        Assert.Equal("Overview Deployments Logs Variables Settings", Places(Item()));
        Assert.Equal("Overview Code Deployments Logs Variables Settings", Places(Item(""" "config":{"source":{"type":"code"}} """)));
        Assert.Equal("Overview Data Backups Logs Settings", Places(Item(service: """ "kind":"database" """)));
        Assert.Equal("Overview Data Logs Settings", Places(Item(service: """ "kind":"database","standbyOf":"01a2835f-a319-7ae6-949e-0fb9034254d3" """)));
        Assert.Equal("Overview Settings", Places(Item(service: """ "kind":"bucket" """)));

        static string Places(CanvasService item) => string.Join(' ', item.Places);
    }

    /// <summary>How long it is so, or what there is to know instead.</summary>
    [Theory]
    [InlineData(""" "state":{"is":"online"},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","startedAt":"2026-12-22T08:00:00Z","liveAt":"2026-12-22T09:00:00Z"} """, "3 hr")]
    [InlineData(""" "state":{"is":"online"},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","startedAt":"2026-12-22T08:00:00Z"} """, "4 hr")]
    [InlineData(""" "state":{"is":"online"},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","liveAt":"2026-12-21T09:00:00Z"} """, "yesterday")]
    [InlineData(""" "state":{"is":"down"},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"crashed","liveAt":"2026-12-20T09:00:00Z","updatedAt":"2026-12-22T11:50:00Z"} """, "10 min")]
    [InlineData(""" "state":{"is":"online","doing":"building"},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","liveAt":"2026-12-20T09:00:00Z"},"next":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d5","status":"building","buildStartedAt":"2026-12-22T11:58:55Z"} """, "1:05")]
    [InlineData(""" "state":{"is":"none","doing":"queued"},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"queued"} """, null)]
    [InlineData(""" "state":{"is":"scheduled"},"config":{"deploy":{"cronSchedule":"0 5 * * *"}},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","config":{"deploy":{"cronSchedule":"0 3 * * *"}}} """, "daily at 03:00 UTC")]
    [InlineData(""" "state":{"is":"none"} """, null)]
    public void BesideItsStateIsHowLongItIsSo(string rest, string? says) => Assert.Equal(says, Item(rest).Aside(Now)?.Says);

    [Fact]
    public void AFunctionSaysHowManyOfItRun()
    {
        var item = Item(""" "state":{"is":"online"},"config":{"source":{"type":"code"},"deploy":{"scale":{"minInstances":0}}},"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","liveAt":"2026-12-20T09:00:00Z"} """);
        Assert.Equal([null, null, "3 instances"], new int?[] { null, 1, 3 }.Select(n => item.Aside(Now, n)?.Says));
    }

    /// <summary>A request in a preview waits for a person. What runs counts, not what is saved.</summary>
    [Theory]
    [InlineData("http", null, true)]
    [InlineData("http", "http", true)]
    [InlineData("repo", "http", true)]
    [InlineData("http", "repo", false)]
    [InlineData("http", "http", false, "u1")] // A folder was deployed over it.
    [InlineData("repo", null, false)]
    public void AScheduledRequestIsNotSentFromAPreview(string saved, string? runs, bool request, string upload = "")
    {
        var deployment = runs == null ? "" : $$""" ,"deployment":{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","status":"active","source":{"upload":"{{upload}}"},"config":{{Config(runs)}} } """;
        var item = Item($$""" "state":{"is":"scheduled"},"config":{{Config(saved)}}{{deployment}} """);
        Assert.Equal((request, false), (item.OnlyByHand(preview: true), item.OnlyByHand(preview: false)));
        Assert.Equal(request ? "Only with Run Now in a preview" : "daily at 03:00 UTC", item.Aside(Now, preview: true)?.Says);
        Assert.Equal("daily at 03:00 UTC", item.Aside(Now)?.Says);

        static string Config(string type) => $$""" {"source":{"type":"{{type}}"},"deploy":{"cronSchedule":"0 3 * * *"} } """;
    }

    [Theory]
    [InlineData("*/15 * * * *", "every 15 minutes")]
    [InlineData("* * * * *", "every minute")]
    [InlineData("0 * * * *", "hourly")]
    [InlineData("@hourly", "hourly")]
    [InlineData("5 * * * *", "hourly at :05")]
    [InlineData("0 */6 * * *", "every 6 hours")]
    [InlineData(" 0 3 * * * ", "daily at 03:00 UTC")]
    [InlineData("30 9 * * mon", "Mondays at 09:30 UTC")]
    [InlineData("0 9 * * 1-5", "weekdays at 09:00 UTC")]
    [InlineData("0 4 1 * *", "on day 1 of the month at 04:00 UTC")]
    // What has no short words is told as it is written.
    [InlineData("7,8 3 * * *", "7,8 3 * * * UTC")]
    [InlineData("0 */5 * * *", "0 */5 * * * UTC")]
    [InlineData("0 3 1 1 *", "0 3 1 1 * UTC")]
    [InlineData("0 3 1 * 1", "0 3 1 * 1 UTC")]
    // What only the server reads.
    [InlineData("@every 90m", "@every 90m")]
    [InlineData("0 25 * * *", "0 25 * * *")]
    [InlineData("0 3 * * 1/2/3", "0 3 * * 1/2/3")]
    public void ASchedulePutsItselfInWords(string schedule, string words) => Assert.Equal(words, Schedule.Words(schedule));

    [Fact]
    public void AnAddressSaysWhatIsInItsWay()
    {
        var domains = Item(""" "domains":[{"hostname":"a.example","dns":{"state":"live"}},{"hostname":"b.example","dns":{"state":"elsewhere","provider":"Cloudflare"}},{"hostname":"c.example","dns":{"state":"missing"}},{"hostname":"*.d.example","dns":{"state":"checking"}},{"hostname":"e.localhost"}] """).Domains!;
        Assert.Equal([null, "Points to Cloudflare", "No DNS record", "Checking…", null], domains.Select(one => one.Word?.Label));
        Assert.Equal([true, true, true, false, true], domains.Select(one => one.Opens));
        Assert.Equal(["https://a.example/", "http://e.localhost/"], new[] { domains[0], domains[4] }.Select(one => one.Url.AbsoluteUri));
    }

    [Theory]
    [InlineData("postgres", "DATABASE_URL=postgresql://app:p@ss:w@db.servera.internal:5432/app", "postgresql://app:•••@db.servera.internal:5432/app", false)]
    [InlineData("postgres", "DATABASE_URL=postgresql://a:b@inside:5432/app;DATABASE_PUBLIC_URL=postgresql://a:b@far.example:15432/app;SERVERA_TCP_PROXY_DOMAIN=far.example;SERVERA_TCP_PROXY_PORT=15432", "postgresql://a:•••@far.example:15432/app", true)]
    // A standby has no address of its own.
    [InlineData("postgres", "POSTGRES_USER=app;POSTGRES_PASSWORD=p/w;POSTGRES_DB=shop", "postgresql://app:•••@api.servera.internal:5432/shop", false)]
    // A sealed password is not given out.
    [InlineData("redis", "", "api.servera.internal:6379", false)]
    [InlineData("clickhouse", "DATABASE_URL=x", null, false)]
    public void ADatabaseSaysHowToConnect(string template, string variables, string? masked, bool open)
    {
        var way = DatabaseWay.Of(Item(service: $""" "kind":"database","template":"{template}" """), variables.Split(';').Where(one => one.Length > 0).Select(one => one.Split('=', 2)).ToDictionary(one => one[0], one => one[1]));
        Assert.Equal((masked, open), (way?.Masked, way?.Public ?? false));
    }

    [Fact]
    public void ACopiedPasswordIsWhole() =>
        Assert.Equal("postgresql://postgres:p%2Fw@api.servera.internal:5432", DatabaseWay.Of(Item(service: """ "kind":"database","template":"postgres" """), new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = "p/w" })!.Address);

    [Theory]
    [InlineData("""{"status":"succeeded","exitCode":0}""", "Finished in 4 s", null)]
    [InlineData("""{"status":"failed","exitCode":137}""", "Failed after 4 s", "It was killed, usually for lack of memory")]
    [InlineData("""{"status":"failed","exitCode":2}""", "Failed after 4 s", "Exit code 2")]
    [InlineData("""{"status":"failed","exitCode":2,"detail":"exited with 2, it last printed: no such table"}""", "Failed after 4 s", "no such table")]
    [InlineData("""{"status":"failed","detail":"image not found"}""", "Failed", "Image not found")]
    [InlineData("""{"status":"skipped"}""", "Skipped", "The one before it was still running")]
    public void ARunSaysHowItWent(string run, string title, string? note)
    {
        var read = JsonSerializer.Deserialize($$"""{"runs":[{"id":"01a2835f-a319-7ae6-949e-0fb9034254d4","startedAt":"2026-12-21T21:21:17Z","finishedAt":"2026-12-21T21:21:21Z",{{run[1..]}}]}""", Answers.Default.CronRuns)!.Runs![0];
        Assert.Equal((title, note), read.Words);
    }

    [Fact]
    public void WhatARunPrintedHasNoColoursOfATerminal()
    {
        var run = new CronRun(Guid.Empty, "succeeded", null, null, null, "\e[32mdone\e[0m\n", 0, Now, Now);
        Assert.Equal(("done\n", false), run.Printed);
        Assert.Equal(("the end", true), (run with { Output = "…\nthe end" }).Printed);
        Assert.Equal(("…of a long line", true), (run with { Output = "…of a long line" }).Printed);
    }

    /// <summary>Each place once for each way it went: what is asked every second does not push out the rest.</summary>
    [Fact]
    public void AFunctionSaysWhatItWasAsked()
    {
        Invocation Call(string path, int status) => new(0, "GET", path, status, 1, null);
        var asked = new FunctionActivity(true, 1, null, new[] { Call("/a?x=1", 200), Call("/a", 204), Call("/a", 500), Call("/b", 404), Call("/a?x=2", 200), Call("/b", 0) }).Asked().ToList();
        Assert.Equal(["/a?x=1 200", "/a 500", "/b 404", "/b 0"], asked.Select(one => $"{one.Path} {one.Status}"));
        Assert.Equal([false, true, false, true], asked.Select(one => one.Broke));
    }

    [Fact]
    public void ARowOfAFunctionStaysInItsPlace()
    {
        static FunctionActivity Lately(params string[] paths) => new(true, 1, null, [.. paths.Select(path => new Invocation(0, "GET", path, 200, 1, null))]);
        IReadOnlyList<string> order = [];
        Assert.Equal(["/a", "/b"], Lately("/a", "/b").Asked(ref order).Select(one => one.Path));
        // Asked again it stands where it was, and a new one comes on top.
        Assert.Equal(["/a", "/b?x"], Lately("/b?x", "/a").Asked(ref order).Select(one => one.Path));
        Assert.Equal(["/c", "/a", "/b"], Lately("/c", "/b", "/a").Asked(ref order).Select(one => one.Path));
        // Also after it was gone for a while.
        Assert.Equal(["/c", "/b"], Lately("/b", "/c").Asked(ref order).Select(one => one.Path));
        Assert.Equal(["/a", "/b"], Lately("/b", "/a").Asked(ref order).Select(one => one.Path));
    }

    [Fact]
    public void ARequestOfAFunctionSaysWhatItsRowDoesNot()
    {
        var at = new DateTimeOffset(2026, 3, 4, 12, 0, 0, TimeSpan.Zero);
        Invocation Call(int status, bool cold = false) => new(at.ToUnixTimeMilliseconds(), "GET", "/", status, 1300, cold, 1);
        Assert.Equal(new[] { "200 in 1.3 s · cold start · ", "1.3 s · ", "" }.Select(one => one + Format.DateTime(at)), new[] { Call(200, cold: true), Call(502), Call(0) }.Select(one => one.Exactly));
        Assert.Equal([null, null, "Answered 502", "No answer after 1.3 s"], new[] { Call(200), Call(404), Call(502), Call(0) }.Select(one => one.Trouble));
        // It is told of when it is answered: what it printed came before.
        Assert.Equal(("2026-03-04T11:59:58.680Z", "2026-03-04T12:00:00.500Z"), (Call(200).Span.From, Call(200).Span.Until));
        LogRecord By(string replica) => new(1, "", at, null, "", "", replica, "stdout", "info", "", []);
        Assert.Equal([true, false, false], new[] { By("fn-1"), By("fn-0"), By("fn-11") }.Select(line => Call(200).Wrote(line)));
    }

    [Fact]
    public void OnlyReplicasThatAreNotWellAreNamed()
    {
        const string replicas = """ "replicas":[{"name":"srv-api-2","state":"unhealthy"},{"name":"srv-api-0","state":"healthy"},{"name":"srv-api-1","state":"healthy","oomKilled":true}] """;
        Assert.Equal([1, 2], Item($$""" "state":{"is":"online"},{{replicas}}""").Unwell.Select(one => one.Number));
        Assert.Empty(Item($$""" "state":{"is":"down"},{{replicas}}""").Unwell);
        Assert.Empty(Item(""" "state":{"is":"online"},"replicas":[{"name":"srv-api-0","state":"unhealthy"}] """).Unwell);
    }

    // MARK: Small charts

    private static Reading At(double minutes, double value = 1) => new(Now.AddMinutes(minutes), value);

    [Fact]
    public void ALineIsCutWhereNothingWasMeasured()
    {
        var line = new TrendLine(new[] { At(-200), At(-60), At(-45), At(-30, double.NaN), At(-15), At(0), At(60) }, Now.AddMinutes(-180), Now);
        Assert.Equal([4], line.Stretches.Select(one => one.Count));
        line = new(new[] { At(-90), At(-75), At(-60), At(-15), At(0) }, Now.AddMinutes(-180), Now);
        Assert.Equal([3, 2], line.Stretches.Select(one => one.Count));
        // Two readings say nothing about how often there is one.
        Assert.Single(new TrendLine(new[] { At(-170), At(0) }, Now.AddMinutes(-180), Now).Stretches);
        Assert.Empty(new TrendLine([], Now.AddMinutes(-180), Now).Stretches);
    }

    [Fact]
    public void AReadingStandsAtItsTimeAndUnderTheMost()
    {
        var line = new TrendLine(new[] { At(-90, 5), At(0, 10) }, Now.AddMinutes(-180), Now, limit: 20);
        Assert.Equal((100, 200), (line.X(Now.AddMinutes(-90), 200), line.X(Now, 200)));
        Assert.Equal((46, 3), (line.Y(0, 56), line.Y(20, 56)));
        Assert.Equal(3, new TrendLine(new[] { At(0, 10) }, Now.AddMinutes(-180), Now).Y(10, 56));
        // One that was always at nothing lies at the foot.
        Assert.Equal(46, new TrendLine(new[] { At(0, 0) }, Now.AddMinutes(-180), Now).Y(0, 56));
        Assert.Equal([5, 5, 10], new double[] { 0, 140, 160 }.Select(x => line.Near(x, 200)!.Value.Value));
        Assert.Null(new TrendLine([], Now.AddMinutes(-180), Now).Near(5, 200));
    }

    [Fact]
    public void RequestsAreCountedAMinuteAndTheRunningStepIsLeftOut()
    {
        var metrics = JsonSerializer.Deserialize("""{"points":[{"ts":"2026-12-22T11:50:00Z","requests":10},{"ts":"2026-12-22T11:55:00Z","requests":0},{"ts":"2026-12-22T12:00:00Z","requests":7}]}""", Answers.Default.HttpMetrics)!;
        Assert.Equal([2, 0], metrics.Rate.Select(one => one.Value));
        Assert.Empty(new HttpMetrics(null).Rate);
    }

    [Fact]
    public void ThePageAsksOnlyForWhatNeedsAPerson()
    {
        var item = Item(""" "attention":[{"title":"No port","kind":"port","tab":"settings","section":"networking"},{"title":"A backup is worth it","idea":true,"kind":"backup"},{"title":"Choose a source","idea":true,"kind":"source","tab":"settings","section":"source"},{"title":"No DNS record","kind":"domain"},{"title":"A key is missing","tab":"variables"},{"title":"A secret was shown","kind":"secret","tab":"settings"}] """);
        Assert.Equal(["No port", "Choose a source", "A key is missing", "A secret was shown"], item.Needs.Select(one => one.Title));
        Assert.Equal([ServicePlace.Settings, ServicePlace.Settings, ServicePlace.Variables, ServicePlace.Deployments], item.Needs.Select(one => one.Place));
        Assert.Equal(["Port", "Source", "Variables", "Deployment"], item.Needs.Select(one => one.Where));
    }

    [Theory]
    [InlineData("exited with 1, it last printed: Cannot find module", "Cannot find module")]
    [InlineData("image not found", "Image not found")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void AFunctionSaysWhyItDidNotStart(string? error, string? says) => Assert.Equal(says, new FunctionActivity(true, 0, error, null).Failure);

    [Theory]
    [InlineData("unhealthy", null, false, "Unhealthy")]
    [InlineData("starting", "waiting for its port", false, "Starting: waiting for its port")]
    [InlineData("exited", null, true, "Out of memory")]
    public void AReplicaSaysWhatIsWrong(string state, string? detail, bool memory, string says) => Assert.Equal(says, new Replica("api-1", state, detail, memory, null).Says);

    [Fact]
    public void TheBarNamesAServiceBeforeItsProjectIsThere()
    {
        ServicePreview preview = new(Guid.Empty, "api", "app", null, null, "code", null, null, null, null, null, null, new("down", null, null, null));
        var brief = ServiceBrief.Of(preview);
        Assert.Equal((CardFace.MarkOf("app", null, null, "code", null), "api – Down"), (brief.Mark, brief.Said));
        Assert.Contains(ServicePlace.Code, brief.Places);
        // The same as when it is there.
        var known = ServiceBrief.Of(Item(""" "config":{"source":{"type":"code"}},"state":{"is":"online"} """));
        Assert.Equal(brief.Places, known.Places);
        Assert.Equal((brief.Mark, "Api"), (known.Mark, known.Said));
        // A neighbour may not have the word that was open.
        Assert.Equal((ServicePlace.Logs, ServicePlace.Overview), (known.In(ServicePlace.Logs), known.In(ServicePlace.Backups)));
    }

    [Fact]
    public void TheArrowKeysGoToTheNextCardThatWay()
    {
        // web over api, worker beside that, and two under it.
        (string Name, int X, int Y)[] places = [("web", 0, 0), ("api", 0, 240), ("worker", 360, 240), ("postgres", -180, 480), ("redis", 180, 480)];
        var scene = new MapScene(new Canvas(places.Select(one => new CanvasService(new(Guid.NewGuid(), one.Name, "app", null, null, one.X, one.Y), null, null, null, null, null, null, null, null)).ToArray(), null));
        Assert.Equal("worker", Go("api", 1, 0));
        Assert.Equal("web", Go("api", 0, -1));
        Assert.Equal("api", Go("web", 0, 1));
        Assert.Equal("redis", Go("worker", 0, 1));
        Assert.Equal("redis", Go("postgres", 1, 0));
        Assert.Null(Go("web", 0, -1));
        Assert.Null(Go("worker", 1, 0));

        string? Go(string from, int x, int y) => scene.Beside(scene.Cards.Single(card => card.Face.Name == from), x, y)?.Face.Name;
    }
}
