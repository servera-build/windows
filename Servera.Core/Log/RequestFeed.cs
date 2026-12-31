using System.Text.Json;

namespace Servera.Core.Log;

/// <summary>Some requests, the newest first.</summary>
/// <param name="Silent">So many servers did not answer.</param>
public sealed record RequestPage(IReadOnlyList<EdgeRequest> Found, int Silent = 0);

/// <summary>Where requests come from.</summary>
public interface IRequestSource
{
    /// <summary>The newest ones, or those since a moment.</summary>
    Task<RequestPage> Page(int limit, DateTimeOffset? since = null, CancellationToken stop = default);
}

/// <summary>What a service was asked through its domains: <c>GET /services/{id}/http-logs</c>.</summary>
public sealed class RequestSource(HttpClient http, Guid service, Guid? environment) : IRequestSource
{
    public async Task<RequestPage> Page(int limit, DateTimeOffset? since = null, CancellationToken stop = default) =>
        (await LogSource.Get(http, $"services/{service}/http-logs?{LogSource.Of(("environment", environment?.ToString()), ("limit", $"{limit}"), ("since", since is { } at ? LogSpan.Text(at) : null))}",
            answer => new RequestPage(EdgeRequest.Of(answer), answer.TryGetProperty("warnings", out var silent) && silent.ValueKind == JsonValueKind.Array ? silent.GetArrayLength() : 0), stop))!;
}

/// <summary>
/// The requests of a service as someone reads them: the last few thousand, which is all the edges remember, and new ones every
/// few seconds.
/// </summary>
/// <param name="far">One of all that are kept is looked for, not only the newest.</param>
public sealed class RequestFeed(IRequestSource source, bool far = false, TimeProvider? clock = null)
{
    /// <summary>The edges keep this many, and nothing older; so many are read at first.</summary>
    public const int Kept = 5000, First = 1000;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(3);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly CancellationTokenSource _stop = new();
    private readonly HashSet<string> _known = [];
    private long _count;
    private bool _asking;

    public event Action? Changed;

    /// <summary>The oldest first, each with its line; null until the first answer.</summary>
    public IReadOnlyList<(EdgeRequest Request, LogLine Line)>? All { get; private set; }
    /// <summary>There are older ones.</summary>
    public bool More { get; private set; }
    /// <summary>Why there are none.</summary>
    public string? Failure { get; private set; }
    /// <summary>There were some, and nobody answers any more.</summary>
    public bool Lost { get; private set; }
    /// <summary>Servers that did not answer.</summary>
    public int Silent { get; private set; }

    /// <summary>Reads for as long as someone shows it.</summary>
    public async Task Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            await Load(Next);
            try { await Task.Delay(Every, _clock, _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Nobody shows it any more.</summary>
    public void Stop() => _stop.Cancel();

    public Task Retry() => Load(Next);

    private int? Next => All != null ? null : far ? Kept : First;

    /// <summary>All that are kept.</summary>
    public Task Older() => More ? Load(Kept) : Task.CompletedTask;

    /// <param name="limit">So many of the newest; without one, only what is new.</param>
    private async Task Load(int? limit)
    {
        if (_asking) return;
        _asking = true;
        var was = (All, More, Failure, Lost, Silent);
        try
        {
            // With a little of what is known: the servers' clocks are not quite the same.
            var since = limit == null && All is { Count: > 0 } all ? all[^1].Request.At - TimeSpan.FromSeconds(5) : (DateTimeOffset?)null;
            var page = await source.Page(limit ?? Kept, since, _stop.Token);
            if (_stop.IsCancellationRequested) return;
            Merge(page.Found);
            if (limit is { } most) More = page.Found.Count >= most && most < Kept;
            (Silent, Failure, Lost) = (page.Silent, null, false);
        }
        catch (OperationCanceledException) { return; }
        catch (LogUnread e)
        {
            if (_stop.IsCancellationRequested) return;
            if (All == null) Failure = e.Message; else Lost = true;
        }
        finally { _asking = false; }
        if (was != (All, More, Failure, Lost, Silent)) Changed?.Invoke();
    }

    private void Merge(IReadOnlyList<EdgeRequest> found)
    {
        var added = found.Reverse().Where(one => _known.Add(one.Key)).Select(one => (one, one.Line(++_count))).ToArray();
        if (All != null && added.Length == 0) return;
        var all = (All ?? []).Concat(added);
        // A server may answer late, with some from between.
        if (All is { Count: > 0 } had && added[0].one.At < had[^1].Request.At) all = all.OrderBy(one => one.Item1.At);
        All = [.. all.TakeLast(Kept)];
        // Those that are gone are not told again.
        if (_known.Count > 4 * Kept) _known.IntersectWith(All.Select(one => one.Request.Key));
    }
}
