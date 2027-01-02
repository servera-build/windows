using System.Net;
using System.Text.Json;

namespace Servera.Core.Log;

/// <summary>So many lines in a step of time, and so many of them errors.</summary>
public sealed record LogBar(DateTimeOffset At, int Total, int Errors);

/// <summary>An answer that is none.</summary>
/// <param name="says">The installation's own words, or that nobody answered.</param>
/// <param name="refused">It answered, and what was asked for is at fault.</param>
public sealed class LogUnread(string says, bool refused = false) : Exception(says)
{
    public bool Refused => refused;
}

/// <summary>Where lines come from.</summary>
public interface ILogSource
{
    /// <summary>Lines of a search in a span, the oldest first: its newest, or the ones before or after a place in it.</summary>
    Task<LogPage> Page(string q, LogSpan span, string? before = null, string? after = null, int limit = 300, CancellationToken stop = default);

    /// <summary>A line and what its service wrote before and after it; null once it is no longer kept.</summary>
    Task<LogPage?> Around(long line, int count, CancellationToken stop = default);
}

/// <summary>The lines of a project's environment, or of one of its services: <c>GET /projects/{id}/logs</c>.</summary>
public sealed class LogSource(HttpClient http, Guid project, Guid? environment, Guid? service = null) : ILogSource
{
    public async Task<LogPage> Page(string q, LogSpan span, string? before = null, string? after = null, int limit = 300, CancellationToken stop = default) =>
        (await Get("", Asked(q, span, ("limit", $"{limit}"), ("before", before), ("after", after)), Read, stop))!;

    public Task<LogPage?> Around(long line, int count, CancellationToken stop = default) => Get($"/{line}/context", Here(("n", $"{count}")), Read, stop, mayBeGone: true);

    /// <summary>How much was written over a span, in so many steps.</summary>
    public async Task<IReadOnlyList<LogBar>> Bars(string q, LogSpan span, int steps, CancellationToken stop = default) => (await Get("/histogram", Asked(q, span, ("steps", $"{steps}")), answer =>
    {
        int Count(JsonElement one, string name) => one.TryGetProperty(name, out var n) && n.TryGetInt32(out var count) ? count : 0;
        return answer.GetProperty("buckets").EnumerateArray().Select(one => new LogBar(one.GetProperty("ts").GetDateTimeOffset(), Count(one, "error") + Count(one, "warn") + Count(one, "info") + Count(one, "debug"), Count(one, "error"))).ToArray();
    }, stop))!;

    /// <summary>The fields recent lines were written with.</summary>
    public async Task<IReadOnlyList<string>> Fields(CancellationToken stop = default) => (await Get("/attributes", Here(), answer =>
        answer.TryGetProperty("attributes", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Select(one => one.GetString() ?? "").ToArray() : [], stop))!;

    private static LogPage Read(JsonElement answer)
    {
        var page = LogPage.Of(answer);
        // Thousands of lines are read here, not where the window is drawn.
        _ = page.Read;
        return page;
    }

    private string Asked(string q, LogSpan span, params (string Name, string? Value)[] more) =>
        Here([("q", q == "" ? null : q), ("from", span.From), ("until", span.Until), ("services", service?.ToString()), .. more]);

    private string Here(params (string Name, string? Value)[] all) => Of([("environment", environment?.ToString()), .. all]);

    private Task<T?> Get<T>(string path, string query, Func<JsonElement, T> read, CancellationToken stop, bool mayBeGone = false) where T : class =>
        Get(http, $"projects/{project}/logs{path}?{query}", read, stop, mayBeGone);

    /// <summary>What was asked, without what has no value.</summary>
    internal static string Of(params (string Name, string? Value)[] all) => string.Join('&', all.Where(one => one.Value != null).Select(one => $"{one.Name}={Uri.EscapeDataString(one.Value!)}"));

    /// <summary>An answer of the installation, read where the window is not drawn. What it cannot give it says as a <see cref="LogUnread"/>.</summary>
    internal static Task<T?> Get<T>(HttpClient http, string address, Func<JsonElement, T> read, CancellationToken stop, bool mayBeGone = false) where T : class => Task.Run(async () =>
    {
        try
        {
            using var answer = await http.GetAsync(address, stop);
            if (mayBeGone && answer.StatusCode == HttpStatusCode.NotFound) return null;
            // Only what stands in front of Servera answered.
            if (answer.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) throw new LogUnread(Away);
            using var said = await JsonDocument.ParseAsync(await answer.Content.ReadAsStreamAsync(stop), cancellationToken: stop);
            if (answer.IsSuccessStatusCode) return read(said.RootElement);
            var why = said.RootElement.ValueKind == JsonValueKind.Object && said.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString()! : Away;
            throw new LogUnread(why, (int)answer.StatusCode is >= 400 and < 500);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException or OperationCanceledException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new LogUnread(Away); }
    }, stop);

    /// <summary>Nobody answered, or only what stands in front of Servera did.</summary>
    public const string Away = "Servera did not answer";
}
