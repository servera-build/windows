using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Servera.Core.Log;
using Servera.Core.Map;
using Servera.Core.Model;

namespace Servera.Core.Tests;

public class DemoTests
{
    private const string Storefront = "projects/01a2835f-8abb-71ae-ba42-734f77c3e087";
    private const string Production = "environment=01a2835f-8abb-71c3-90ee-8fac8151cd1e";

    private static readonly Demo Recorded = new(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "demo.json")));
    private static readonly HttpClient Client = new(new DemoHandler(Recorded)) { BaseAddress = new(Demo.Address, "/api/v1/") };

    [Fact]
    public async Task AProjectsMapIsAnsweredWithoutAServer()
    {
        var projects = await Client.GetFromJsonAsync("projects", Answers.Default.IReadOnlyListProjectSummary, TestContext.Current.CancellationToken);
        Assert.Equal(["docs", "analytics", "storefront"], projects!.Select(one => one.Name));

        var canvas = await Client.GetFromJsonAsync($"{Storefront}/canvas?{Production}", Answers.Default.Canvas, TestContext.Current.CancellationToken);
        var observed = await Client.GetFromJsonAsync($"{Storefront}/observability?metric=requests&since=1h&{Production}", Answers.Default.Observed, TestContext.Current.CancellationToken);
        var scene = new MapScene(canvas!, MapScene.Pulses(observed));

        Assert.Equal(["api", "postgres", "redis", "web", "worker"], scene.Cards.Select(card => card.Face.Name).Order());
        Assert.Equal(3, scene.Links.Count);
        var web = scene.Cards.Single(card => card.Face.Name == "web");
        Assert.Equal((CardMark.Nginx, "web-storefront.acme.example", LineTone.Quiet), (web.Face.Mark, web.Face.Line!.Text, web.Face.Line.Tone));
        Assert.Equal("web, Online, web-storefront.acme.example", web.Face.Spoken);
        Assert.Equal(1, MapScene.Smooth(web.Face.Pulse!).Max());
        var postgres = scene.Cards.Single(card => card.Face.Name == "postgres");
        Assert.Equal((CardMark.Postgres, null, "postgres-volume", 113), (postgres.Face.Mark, postgres.Face.Line, postgres.Face.Disk, postgres.Box.Height));
        Assert.Equal(CardMark.Docker, scene.Cards.Single(card => card.Face.Name == "worker").Face.Mark);
        Assert.Same(web, scene.Hit(new(200, 40)));
        Assert.Null(scene.Hit(new(-10, 40)));
    }

    [Fact]
    public async Task IdsMayHaveCapitalsAndAnotherTimeRangeGetsTheClosest()
    {
        async Task<string> Get(string address) => await Client.GetStringAsync(address, TestContext.Current.CancellationToken);
        Assert.Equal(JsonDocument.Parse(await Get($"{Storefront}/canvas?{Production}")).RootElement.GetProperty("services").GetArrayLength(),
            JsonDocument.Parse(await Get($"{Storefront.ToUpperInvariant().Replace("PROJECTS", "projects")}/canvas?{Production.ToUpperInvariant().Replace("ENVIRONMENT", "environment")}")).RootElement.GetProperty("services").GetArrayLength());
        // Three days were not recorded; what was asked for otherwise still counts.
        var closest = JsonDocument.Parse(await Get($"{Storefront}/observability?metric=requests&since=3d&{Production}")).RootElement;
        Assert.Equal("requests", closest.GetProperty("metric").GetString());
    }

    [Fact]
    public async Task ALineHasTheSameTimeHoweverOftenItIsAskedFor()
    {
        async Task<string> Lines() => await Client.GetStringAsync($"{Storefront}/logs?{Production}", TestContext.Current.CancellationToken);
        var first = await Lines();
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(first, await Lines());
    }

    /// <summary>Only what a whole project was asked is recorded: a service's own is picked out of it.</summary>
    [Fact]
    public async Task AServiceSaysWhatItWasAskedAndWhatItWroteMeanwhile()
    {
        var api = Guid.Parse("01a2835f-a361-7494-87a2-7c36ceb590f0");
        var stop = TestContext.Current.CancellationToken;
        var all = (await new RequestSource(Client, api, null).Page(1000, stop: stop)).Found;
        Assert.Equal((50, "api-storefront.acme.example"), (all.Count, all.Select(one => one.Host).Distinct().Single()));
        Assert.InRange(DateTimeOffset.UtcNow - all[0].At, TimeSpan.Zero, TimeSpan.FromMinutes(5));
        Assert.Equal(all.Take(10).Select(one => one.Key), (await new RequestSource(Client, api, null).Page(10, stop: stop)).Found.Select(one => one.Key));
        var since = all[7].At;
        Assert.Equal(all.Where(one => one.At >= since).Select(one => one.Key), (await new RequestSource(Client, api, null).Page(1000, since, stop)).Found.Select(one => one.Key));
        Assert.Empty((await new RequestSource(Client, Guid.NewGuid(), null).Page(1000, stop: stop)).Found);

        var span = new LogSpan(since - TimeSpan.FromSeconds(5), since);
        var wrote = (await new LogSource(Client, Guid.Parse(Storefront[9..]), null, api).Page("", span, stop: stop)).Lines;
        Assert.NotEmpty(wrote);
        Assert.All(wrote, line => Assert.InRange(line.At, since - TimeSpan.FromSeconds(5), since));
    }

    [Fact]
    public async Task NothingInItChanges()
    {
        var answer = await Client.PostAsync($"{Storefront}/arrange", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal(Demo.Refusal, JsonDocument.Parse(await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.GetProperty("error").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync("nowhere", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public void EveryTimeIsAsFarInThePastAsWhenItWasRecorded()
    {
        static DateTimeOffset Created(Demo.Answer? answer) => JsonDocument.Parse(answer!.Body!).RootElement[0].GetProperty("createdAt").GetDateTimeOffset();
        var recordedAt = DateTimeOffset.Parse("2026-12-22T02:21:17Z", System.Globalization.CultureInfo.InvariantCulture);
        var address = new Uri(Demo.Address, "/api/v1/projects");
        var then = Created(Recorded.Get(address, recordedAt));
        Assert.Equal(DateTimeOffset.Parse("2026-12-22T01:31:05.295Z", System.Globalization.CultureInfo.InvariantCulture), then);
        Assert.Equal(then.AddDays(40), Created(Recorded.Get(address, recordedAt.AddDays(40))));
    }


    [Fact]
    public async Task ALogIsAskedAsAnInstallationIs()
    {
        var stop = TestContext.Current.CancellationToken;
        LogSource Of(string? service = null) => new(Client, Guid.Parse(Storefront["projects/".Length..]), Guid.Parse(Production["environment=".Length..]), service == null ? null : Guid.Parse(service));
        var (all, api) = (Of(), Of("01a2835f-a361-7494-87a2-7c36ceb590f0"));
        var page = await api.Page("", new("1h"), stop: stop);
        Assert.Equal((124, true), (page.Lines.Count, page.More));
        Assert.All(page.Lines, line => Assert.Equal("api", line.ServiceName));
        // It was just written, and says what is worth reading.
        Assert.InRange(DateTimeOffset.UtcNow - page.Lines[^1].At, TimeSpan.Zero, TimeSpan.FromMinutes(1));
        Assert.Equal(["time", "method", "route", "status", "durationMs", "requestId"], page.Read[0].Fields.Select(one => one.Name));
        Assert.Equal(300, (await all.Page("", new("1h"), stop: stop)).Lines.Count);

        // Searches, and what lies beyond the recording.
        var failed = await all.Page("@level:error", new("1h"), stop: stop);
        Assert.Equal(["error"], failed.Lines.Select(line => line.Level));
        Assert.NotEmpty((await all.Page("packed -@service:api", new("1h"), stop: stop)).Lines);
        Assert.All((await api.Page("@status:200", new("1h"), stop: stop)).Lines, line => Assert.Equal("200", line.Value("status")));
        Assert.Empty((await api.Page("no such thing", new("1h"), stop: stop)).Lines);
        // Each way of an OR, and AND says nothing.
        var mixed = (await all.Page("packed OR @status:200 AND @service:api", new("1h"), stop: stop)).Lines;
        Assert.Contains(mixed, line => line.Message.Contains("packed", StringComparison.Ordinal));
        Assert.Contains(mixed, line => line.Value("status") == "200");
        Assert.All(mixed, line => Assert.True(line.Message.Contains("packed", StringComparison.Ordinal) || line.ServiceName == "api" && line.Value("status") == "200"));
        var before = await api.Page("", new("1h"), before: page.Lines[0].Cursor(), stop: stop);
        Assert.Equal((0, false), (before.Lines.Count, before.More));

        // The lines on both sides of one of them, as an open one asks for them.
        var middle = page.Lines[60];
        long[] Ids(LogPage one) => [.. one.Lines.Select(line => line.Id)];
        long[] known = Ids(page);
        foreach (var (from, until, more, near) in new[]
        {
            (0, 61, false, await api.Page("", new("1h"), before: middle.Cursor(1), stop: stop)),
            (40, 60, true, await api.Page("", new("1h"), before: middle.Cursor(), limit: 20, stop: stop)),
            (0, 60, false, await api.Page("", new("1h"), before: middle.Cursor(), limit: 60, stop: stop)),
            (61, 81, true, await api.Page("", new("1h"), after: middle.Cursor(), limit: 20, stop: stop)),
            (124, 124, false, await api.Page("", new("1h"), after: page.Lines[^1].Cursor(), stop: stop)),
        })
        {
            Assert.Equal(known[from..until], Ids(near));
            Assert.Equal(more, near.More);
        }
        // Since a moment.
        Assert.Equal(known[60..], Ids(await api.Page("", new(middle.Ts), stop: stop)));

        var bars = await api.Bars("", new("1h"), 120, stop);
        Assert.Equal((702, 4), (bars.Sum(one => one.Total), bars.Sum(one => one.Errors)));
        Assert.Contains("orderId", await all.Fields(stop));

        // What its service wrote around a line; one that is no longer kept.
        Assert.Equal(known[55..66], Ids((await api.Around(middle.Id, 5, stop))!));
        Assert.Null(await api.Around(1, 5, stop));
    }

    [Fact]
    public async Task WhatIsNoAnswerSaysWhy()
    {
        var stop = TestContext.Current.CancellationToken;
        LogSource With(HttpStatusCode status, string body) => new(new HttpClient(new Fixed(status, body)) { BaseAddress = Demo.Address }, Guid.Empty, null);
        async Task<(string, bool)> Why(HttpStatusCode status, string body) => await Assert.ThrowsAsync<LogUnread>(() => With(status, body).Page("a", new("1h"), stop: stop)) is var said ? (said.Message, said.Refused) : default;
        Assert.Equal(("a quote is not closed", true), await Why(HttpStatusCode.BadRequest, """{"error":"a quote is not closed"}"""));
        Assert.Equal(("Servera did not answer", false), await Why(HttpStatusCode.BadGateway, "<html>"));
        Assert.Equal(("Servera did not answer", false), await Why(HttpStatusCode.OK, "<html>"));
        Assert.Equal(("broken", false), await Why(HttpStatusCode.InternalServerError, """{"error":"broken"}"""));
    }

    private sealed class Fixed(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
}
