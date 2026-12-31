using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Servera.Core.Frame;
using Servera.Core.Log;

namespace Servera.Core.Model;

/// <summary>What a service used: <c>GET /services/{id}/metrics</c>.</summary>
public sealed record ResourceMetrics(IReadOnlyList<ResourcePoint>? Points);

public sealed record ResourcePoint(DateTimeOffset Ts, double CpuPercent, double MemoryBytes);

/// <summary>What it was asked: <c>GET /services/{id}/http-metrics</c>.</summary>
public sealed record HttpMetrics(IReadOnlyList<HttpPoint>? Points)
{
    /// <summary>
    /// Requests a minute, by the steps they were counted in. The newest step is still being counted: it says less than there
    /// is, and is left out.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<Reading> Rate
    {
        get
        {
            if (Points is not [var first, var second, ..]) return [];
            var minutes = (second.Ts - first.Ts).TotalMinutes;
            return minutes > 0 ? [.. Points.SkipLast(1).Select(one => new Reading(one.Ts, one.Requests / minutes))] : [];
        }
    }
}

public sealed record HttpPoint(DateTimeOffset Ts, double Requests);

/// <summary>A way in for what is not HTTP: <c>GET /services/{id}/tcp-proxies</c>.</summary>
public sealed record TcpProxy(string Domain, int PublicPort, int ApplicationPort);

/// <summary>What its variables come to: <c>GET /services/{id}/variables</c>.</summary>
public sealed record ServiceVariables(IReadOnlyDictionary<string, string>? Resolved);

/// <summary>The runs of a scheduled job, the newest first: <c>GET /services/{id}/cron-runs</c>.</summary>
public sealed record CronRuns(IReadOnlyList<CronRun>? Runs, DateTimeOffset? NextRunAt);

/// <param name="Output">The end of what it printed.</param>
public sealed partial record CronRun(
    Guid Id, string Status, string? Trigger, string? TriggeredByName, string? Detail, string? Output, int? ExitCode, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt)
{
    /// <summary>How it went, and when it failed or did not start, why.</summary>
    [JsonIgnore]
    public (string Title, string? Note) Words
    {
        get
        {
            var took = Format.Duration((FinishedAt ?? StartedAt) - StartedAt);
            return Status switch
            {
                "running" => ("Running", null),
                "skipped" => ("Skipped", "The one before it was still running"),
                "stopped" => ($"Stopped after {took}", null),
                // Without an exit code it never ran to an end, and what the server knows says more than a time.
                "failed" when ExitCode is not { } => ("Failed", Capital(Detail)),
                "failed" => ($"Failed after {took}", ExitCode == 137 ? "It was killed, usually for lack of memory" : Own(Detail) ?? $"Exit code {ExitCode}"),
                _ => ($"Finished in {took}", null),
            };
        }
    }

    /// <summary>What it printed, without the colours of a terminal, and whether that is only the end of it.</summary>
    [JsonIgnore]
    public (string Text, bool Cut) Printed
    {
        get
        {
            var kept = Colours().Replace(Output ?? "", "");
            return kept.StartsWith("…\n", StringComparison.Ordinal) ? (kept[2..], true) : (kept, kept.StartsWith('…'));
        }
    }

    /// <summary>What a program printed about its own end, when the server found it in its output.</summary>
    internal static string? Own(string? detail)
    {
        const string mark = " it last printed: ";
        return detail?.IndexOf(mark, StringComparison.Ordinal) is int at and >= 0 ? detail[(at + mark.Length)..] : null;
    }

    internal static string? Capital(string? said) => said is { Length: > 0 } ? char.ToUpperInvariant(said[0]) + said[1..] : null;

    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Colours();
}

/// <summary>What a function was asked lately: <c>GET /services/{id}/function-activity</c>.</summary>
/// <param name="Running">How many of it run now.</param>
public sealed record FunctionActivity(bool Serverless, int Running, string? LastError, IReadOnlyList<Invocation>? Recent)
{
    /// <summary>Why it did not start the last time, or null when it did.</summary>
    [JsonIgnore]
    public string? Failure => CronRun.Own(LastError) ?? CronRun.Capital(LastError);

    /// <summary>One thing it was asked, as it went the last time: each place once per outcome, the newest first.</summary>
    public IEnumerable<Invocation> Asked() => (Recent ?? []).DistinctBy(one => one.Key);

    /// <summary>The same in the order they first came, so that a row stays where it is while the next answers come in.</summary>
    /// <param name="order">The keys as they stood before; those that are new come on top.</param>
    public IReadOnlyList<Invocation> Asked(ref IReadOnlyList<string> order)
    {
        var asked = Asked().ToArray();
        var places = asked.Select(one => one.Key).Except(order).Concat(order).ToArray();
        order = places;
        return [.. asked.OrderBy(one => Array.IndexOf(places, one.Key))];
    }
}

/// <summary>One request a function answered, or did not: status 0.</summary>
/// <param name="At">Milliseconds since 1970.</param>
/// <param name="Cold">It had to start for it.</param>
/// <param name="Instance">Which of those that run answered it, from 0.</param>
public sealed record Invocation(long At, string Method, string Path, int Status, int DurationMs, bool? Cold, int Instance = 0)
{
    [JsonIgnore]
    public DateTimeOffset Date => DateTimeOffset.FromUnixTimeMilliseconds(At);

    /// <summary>Its path without the query.</summary>
    [JsonIgnore]
    public string Place => Path.Split('?', 2)[0];

    /// <summary>It broke, or gave no answer: trouble of the function's own. An answer of 400 to 499 is the caller's.</summary>
    [JsonIgnore]
    public bool Broke => Status is 0 or >= 500;

    /// <summary>What went wrong, where it is the function's own trouble.</summary>
    [JsonIgnore]
    public string? Trouble => !Broke ? null : Status > 0 ? $"Answered {Status}" : $"No answer after {Format.Duration(TimeSpan.FromMilliseconds(DurationMs))}";

    /// <summary>When it was, how it was answered and how long that took, as far as its row does not say it.</summary>
    [JsonIgnore]
    public string Exactly
    {
        get
        {
            var took = Format.Latency(DurationMs);
            return string.Join(" · ", new[] { Status >= 400 ? took : Status > 0 ? $"{Status} in {took}" : null, Cold == true ? "cold start" : null, Format.DateTime(Date) }.Where(one => one != null));
        }
    }

    /// <summary>When it can have printed something: from its first moment on, and a little after its answer.</summary>
    [JsonIgnore]
    public LogSpan Span => new(Date - TimeSpan.FromMilliseconds(DurationMs + 20), Date + TimeSpan.FromMilliseconds(500));

    /// <summary>Whether a line was written by the instance that answered it.</summary>
    public bool Wrote(LogRecord line) => line.Replica.EndsWith($"-{Instance}", StringComparison.Ordinal);

    [JsonIgnore]
    public string Key => $"{Method} {Place} {(Status is > 0 and < 400 ? "ok" : Status)}";
}
