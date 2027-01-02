using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Servera.Core.Log;

namespace Servera.Core.Model;

/// <summary>
/// The demo: an installation that is not there. Its address answers from what was recorded on a real one
/// (<c>shared/demo.json</c>), so every screen shows what it would show. It needs no network, no account and no server.
/// </summary>
public sealed partial class Demo
{
    public const string Refusal = "This is a demo: nothing in it changes. Connect your own installation to deploy.";
    public static readonly Uri Address = new("https://demo.servera.build/");

    public sealed record Answer(int Status, string ContentType, string? Body, string? Base64);

    private readonly Dictionary<string, Answer> _answers = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Each path's answers with their query, for one the recording did not see (another time range).</summary>
    private readonly ILookup<string, (HashSet<string> Query, Answer Answer)> _byPath;
    private readonly DateTimeOffset _recordedAt;

    /// <param name="recording"><c>shared/demo.json</c>.</param>
    public Demo(Stream recording)
    {
        using var file = JsonDocument.Parse(recording);
        _recordedAt = file.RootElement.GetProperty("recordedAt").GetDateTimeOffset();
        foreach (var one in file.RootElement.GetProperty("answers").EnumerateObject())
        {
            _answers.TryAdd(one.Name, new(one.Value.GetProperty("status").GetInt32(), Text(one.Value, "contentType") ?? "application/json", Text(one.Value, "body"), Text(one.Value, "base64")));
        }
        _byPath = _answers.Where(one => one.Value.Status == 200).OrderBy(one => one.Key, StringComparer.Ordinal).ToLookup(
            one => one.Key.Split('?')[0], one => (Parts(one.Key.Split('?', 2).ElementAtOrDefault(1) ?? ""), one.Value), StringComparer.OrdinalIgnoreCase);

        static string? Text(JsonElement of, string name) => of.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    /// <summary>
    /// The answer to a <c>GET</c>, with every time in it as far from <paramref name="now"/> as it was from the recording. A
    /// query that was not recorded gets the closest answer of its path.
    /// </summary>
    public Answer? Get(Uri address, DateTimeOffset now)
    {
        var query = Parts(Uri.UnescapeDataString(address.Query.TrimStart('?')));
        var path = $"GET {address.AbsolutePath}";
        if (Near().Match(address.AbsolutePath) is { Success: true } near) return Around(near, query, now);
        if (Edge().Match(address.AbsolutePath) is { Success: true } edge) return Requests(edge.Groups[1].Value, query, now);
        var answer = _answers.GetValueOrDefault($"{path}?{string.Join('&', query.OrderBy(part => part, StringComparer.Ordinal))}")
            ?? _byPath[path].OrderBy(one => one.Query.Except(query).Count() + query.Except(one.Query).Count()).Select(one => one.Answer).FirstOrDefault();
        if (answer?.Body is not { } body) return answer;
        if (address.AbsolutePath.EndsWith("/logs", StringComparison.OrdinalIgnoreCase) && address.AbsolutePath.Contains("/projects/", StringComparison.OrdinalIgnoreCase)) body = Lines(body, query, now - _recordedAt);
        return answer with { Body = Shifted(body, now - _recordedAt) };
    }

    /// <summary>A project's logs as they are asked for: the lines of one service, those that fit a search or lie between two moments, and those before or after one of them.</summary>
    private static string Lines(string body, HashSet<string> query, TimeSpan by)
    {
        var page = JsonNode.Parse(body)!.AsObject();
        if (page["entries"] is not JsonArray lines) return body;
        string Asked(string name) => Demo.Asked(query, name);
        var (ways, service) = (LogQuery.Ways(Asked("q")), Asked("services"));
        var (before, after) = (Line(Asked("before")), Line(Asked("after")));
        // Back from now it is all that was recorded.
        var span = LogSpan.Of(Asked("from").ToUpperInvariant(), Asked("until").ToUpperInvariant()) is { Back: null } chosen ? chosen : null;
        var fit = lines.OfType<JsonNode>().Where(line => (service == "" || service.Contains(Said(line, "serviceId"), StringComparison.OrdinalIgnoreCase)) && ways.Any(way => way.All(word => Fits(line, word)))
            && span?.Covers(At(line) + by, default) != false && !(Line(Said(line, "id")) is { } id && (id >= before || id <= after))).ToArray();
        var most = int.TryParse(Asked("limit"), out var limit) ? limit : 300;
        if ((before ?? after) != null) page["hasMore"] = fit.Length > most;
        page["entries"] = new JsonArray([.. (after != null ? fit.Take(most) : fit.TakeLast(most)).Select(line => line.DeepClone())]);
        return page.ToJsonString();

        // A place in a log ends with the number of its line.
        static long? Line(string place) => long.TryParse(place[(place.LastIndexOf('_') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

        static bool Fits(JsonNode line, string word)
        {
            var not = word.Length > 1 && word[0] == '-';
            var bare = (not ? word[1..] : word).Replace("\"", "");
            if (word == "and") return true;
            if (bare is not ['@', ..] || bare.Split(':', 2) is not [var name, var value]) return Said(line, "message").Contains(bare, StringComparison.OrdinalIgnoreCase) != not;
            var said = name[1..] switch { "service" or "level" or "replica" or "stream" => Said(line, name[1..]), "deployment" => Said(line, "deploymentId"), _ => line["attributes"] is { } fields ? Said(fields, name[1..]) : "" };
            return (value.EndsWith('*') ? said.StartsWith(value[..^1], StringComparison.OrdinalIgnoreCase) : said.Equals(value, StringComparison.OrdinalIgnoreCase)) != not;
        }
    }

    private static string Asked(HashSet<string> query, string name) => query.FirstOrDefault(part => part.StartsWith($"{name}=", StringComparison.Ordinal))?[(name.Length + 1)..] ?? "";

    private static string Said(JsonNode line, string name) => line[name]?.ToString() ?? "";

    private static DateTimeOffset At(JsonNode line) => LogText.Moment(Said(line, "ts")) ?? default;

    /// <summary>What a service was asked, out of what its project was: only that was recorded.</summary>
    private Answer Requests(string service, HashSet<string> query, DateTimeOffset now)
    {
        var by = now - _recordedAt;
        var since = LogText.Moment(Asked(query, "since").ToUpperInvariant());
        var most = int.TryParse(Asked(query, "limit"), out var limit) ? limit : 200;
        var found = _byPath.Where(one => one.Key.EndsWith("/observability/http-logs", StringComparison.OrdinalIgnoreCase)).SelectMany(one => one)
            .SelectMany(one => JsonNode.Parse(one.Answer.Body!)!["entries"]!.AsArray()).OfType<JsonNode>()
            .Where(one => Said(one, "serviceId").Equals(service, StringComparison.OrdinalIgnoreCase) && (since == null || At(one) + by >= since)).Take(most).Select(one => one.DeepClone()).ToArray();
        return new(200, "application/json", Shifted(new JsonObject { ["entries"] = new JsonArray(found), ["warnings"] = null }.ToJsonString(), by), null);
    }

    [GeneratedRegex("/services/([^/]+)/http-logs\\z")]
    private static partial Regex Edge();

    /// <summary>A line and those its service wrote before and after it, out of the project's; null for one that was not recorded.</summary>
    private Answer? Around(Match near, HashSet<string> query, DateTimeOffset now)
    {
        var all = _byPath[$"GET {near.Groups[1].Value}"].Select(one => JsonNode.Parse(one.Answer.Body!)?["entries"]).OfType<JsonArray>().Select(one => one.OfType<JsonNode>().ToArray())
            .FirstOrDefault(one => one.Any(line => Said(line, "id") == near.Groups[2].Value));
        if (all?.First(line => Said(line, "id") == near.Groups[2].Value) is not { } it) return null;
        var own = all.Where(line => Said(line, "serviceId") == Said(it, "serviceId")).ToArray();
        var (at, count) = (Array.IndexOf(own, it), int.TryParse(Asked(query, "n"), out var n) ? n : 0);
        var lines = own[Math.Max(0, at - count)..Math.Min(own.Length, at + count + 1)].Select(line => line.DeepClone()).ToArray();
        return new(200, "application/json", Shifted(new JsonObject { ["entries"] = new JsonArray(lines) }.ToJsonString(), now - _recordedAt), null);
    }

    [GeneratedRegex("^(.*/projects/[^/]+/logs)/(\\d+)/context\\z")]
    private static partial Regex Near();

    private static HashSet<string> Parts(string query) => [.. query.ToLowerInvariant().Split('&', StringSplitOptions.RemoveEmptyEntries)];

    private static string Shifted(string text, TimeSpan by) => Time().Replace(text, match =>
    {
        if (!DateTimeOffset.TryParse(match.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return match.Value;
        return (at + by).UtcDateTime.ToString(match.Groups[1].Success ? "yyyy-MM-dd'T'HH:mm:ss.fff'Z'" : "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    });

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(?:Z|[+-]\d{2}:\d{2})")]
    private static partial Regex Time();
}

/// <summary>Answers the demo's requests in the layer that would send them: nothing leaves the PC.</summary>
public sealed class DemoHandler(Demo demo) : HttpMessageHandler
{
    /// <summary>The recording is moved to here once, so that a line has the same time however often it is asked for.</summary>
    private readonly DateTimeOffset _began = DateTimeOffset.UtcNow;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get) return Task.FromResult(Answer(HttpStatusCode.Forbidden, "application/json", Error(Demo.Refusal)));
        var answer = demo.Get(request.RequestUri!, _began);
        if (answer == null) return Task.FromResult(Answer(HttpStatusCode.NotFound, "application/json", Error("not in the demo")));
        return Task.FromResult(Answer((HttpStatusCode)answer.Status, answer.ContentType, answer.Body is { } body ? Encoding.UTF8.GetBytes(body) : Convert.FromBase64String(answer.Base64 ?? "")));

        HttpResponseMessage Answer(HttpStatusCode status, string type, byte[] body)
        {
            var content = new ByteArrayContent(body);
            content.Headers.TryAddWithoutValidation("Content-Type", type);
            return new(status) { Content = content, RequestMessage = request };
        }

        static byte[] Error(string says) => Encoding.UTF8.GetBytes($$"""{"error":"{{says}}"}""");
    }
}
