using System.Net;
using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Servera.Core.Log;

namespace Servera.Core.Model;

/// <summary>A deployment as it goes: what it is, and its lines as they are written.</summary>
/// <param name="pause">Before it asks again, when the connection broke.</param>
public sealed class DeploymentStream(HttpClient http, Guid id, TimeSpan? pause = null)
{
    /// <summary>The newest lines it keeps, and how many of the first ones beside them: a job writes into one log for as long as it is not deployed again.</summary>
    public const int Most = 10_000, First = 2_000;
    private readonly List<DeploymentLine> _lines = [], _first = [];
    private readonly List<LogLine> _shown = [];

    public Guid Id => id;
    public Deployment? Deployment { get; private set; }
    /// <summary>Its log as the server has it, and as it is shown: the newest lines.</summary>
    public IReadOnlyList<DeploymentLine> Lines => _lines;
    public IReadOnlyList<LogLine> Shown => _shown;
    /// <summary>The parts of it, which its first lines tell, also when those are no longer among the newest.</summary>
    public IReadOnlyList<DeployStep> Steps => Deployment is { } one ? DeployStep.Of(one, _first.Count == 0 ? _lines : [.. _first, .. _lines]) : [];
    /// <summary>All of its log is here.</summary>
    public bool Ended { get; private set; }
    /// <summary>It, or its log, could not be read.</summary>
    public bool Failed { get; private set; }
    /// <summary>It is not there, or not any more.</summary>
    public bool Missing { get; private set; }

    /// <summary>Something of it is new.</summary>
    public event Action? Changed;

    /// <summary>Follows it until its log has ended, over as many connections as that takes. One that failed can be followed again.</summary>
    public async Task Follow(CancellationToken stop)
    {
        (Ended, Failed, Missing) = (false, false, false);
        try
        {
            await Refresh(stop);
            while (!Missing && !Ended)
            {
                try
                {
                    await Read(stop);
                    // One that is over ends by itself; a connection that only broke is made again.
                    if (Deployment is { InProgress: false }) Ended = true;
                }
                catch (Exception e) when (IsFailure(e, stop))
                {
                    if (Deployment == null || _lines.Count == 0 && !Deployment.InProgress)
                    {
                        Failed = true;
                        Changed?.Invoke();
                        return;
                    }
                }
                if (Ended) break;
                await Task.Delay(pause ?? TimeSpan.FromSeconds(1.5), stop);
                await Refresh(stop);
            }
            Changed?.Invoke();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    /// <summary>Its stream ends with it: what happens to it after, when it is replaced or stopped, is asked for.</summary>
    public async Task Refresh(CancellationToken stop)
    {
        try
        {
            if (await http.GetFromJsonAsync($"deployments/{id}", Answers.Default.OneDeployment, stop) is { } told) Take(told.Deployment);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            Missing = true;
            Changed?.Invoke();
        }
        catch (Exception e) when (IsFailure(e, stop)) { }
    }

    private static bool IsFailure(Exception e, CancellationToken stop) => e is HttpRequestException or IOException or JsonException || e is OperationCanceledException && !stop.IsCancellationRequested;

    private async Task Read(CancellationToken stop)
    {
        using var answer = await http.GetAsync($"deployments/{id}/logs", HttpCompletionOption.ResponseHeadersRead, stop);
        answer.EnsureSuccessStatusCode();
        await using var body = await answer.Content.ReadAsStreamAsync(stop);
        await foreach (var news in SseParser.Create(body, Parse).EnumerateAsync(stop))
        {
            switch (news.Data)
            {
                case IReadOnlyList<DeploymentLine> lines:
                    // Every connection begins at the first line.
                    var known = _lines.Count > 0 ? _lines[^1].Seq : long.MinValue;
                    var fresh = lines.Where(line => line.Seq > known).ToList();
                    if (fresh.Count == 0) break;
                    _lines.AddRange(fresh);
                    _shown.AddRange(fresh.Select(LogLine.Of));
                    if (_lines.Count - Most is > 0 and var past)
                    {
                        _first.AddRange(_lines.Take(Math.Min(past, First - _first.Count)));
                        _lines.RemoveRange(0, past);
                        _shown.RemoveRange(0, past);
                    }
                    Changed?.Invoke();
                    break;
                case Deployment one: Take(one); break;
                case null when news.EventType == "end":
                    Ended = true;
                    return;
            }
        }

        static object? Parse(string name, ReadOnlySpan<byte> data) => name switch
        {
            "logs" => JsonSerializer.Deserialize(data, Answers.Default.IReadOnlyListDeploymentLine),
            "deployment" => JsonSerializer.Deserialize(data, Answers.Default.Deployment),
            _ => null,
        };
    }

    /// <summary>The newest word on it counts, whichever way it came, and that it is over counts always.</summary>
    private void Take(Deployment one)
    {
        if (Deployment is { } mine)
        {
            if ((one.InProgress || !mine.InProgress) && one.UpdatedAt < mine.UpdatedAt) return;
            // What it changed is not told along with its log.
            one = one with { Changes = one.Changes ?? mine.Changes };
            // It is told again and again as it is.
            if (mine with { Config = one.Config, Check = one.Check, Changes = one.Changes } == one) return;
        }
        Deployment = one;
        Changed?.Invoke();
    }
}
