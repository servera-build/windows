using System.Text.Json;
using System.Text.Json.Serialization;

namespace Servera.Core.Model;

/// <summary>One time a service was deployed: <c>GET /services/{id}/deployments</c>, the newest first.</summary>
/// <param name="StatusDetail">What the server says of its state: what it waits for, or why it failed.</param>
/// <param name="Trigger">What began it: a push, a person, or Servera itself.</param>
/// <param name="TriggeredBy">Who asked for it; nobody did when a push or Servera began it.</param>
/// <param name="Changes">What it changed against the one before it. The first one has none.</param>
/// <param name="Check">What was seen when its pages were opened beside those of the version before.</param>
/// <param name="Config">The settings it was deployed with.</param>
public sealed record Deployment(
    Guid Id, string Status, DateTimeOffset CreatedAt, string? StatusDetail = null, string? Trigger = null, Guid? TriggeredBy = null,
    DeploymentSource? Source = null, string? Image = null, string? ChangeMessage = null, DeploymentChanges? Changes = null, DeploymentCheck? Check = null,
    ServiceConfig? Config = null, DateTimeOffset? UpdatedAt = null, DateTimeOffset? BuildStartedAt = null, DateTimeOffset? BuildFinishedAt = null,
    DateTimeOffset? StartedAt = null, DateTimeOffset? FinishedAt = null, DateTimeOffset? LiveAt = null)
{
    /// <summary>It is on its way.</summary>
    [JsonIgnore]
    public bool InProgress => Status is "waiting" or "moving" or "queued" or "building" or "deploying";
}

/// <summary>One of them alone, which has its containers beside it: <c>GET /deployments/{id}</c>.</summary>
public sealed record OneDeployment(Deployment Deployment);

/// <param name="Upload">The folder it was made of, when that came from a computer.</param>
/// <param name="PutBack">The older deployment this one puts back.</param>
/// <param name="Release">The release: line of its Procfile, which runs before it starts.</param>
public sealed record DeploymentSource(
    string? Upload = null, string? Repo = null, string? Branch = null, string? Commit = null, string? Message = null, string? AuthorName = null, string? Image = null, Guid? PutBack = null, string? Release = null);

/// <param name="Code">Another commit, folder, function's code or build of the image.</param>
/// <param name="Variables">Only for who may read variables.</param>
public sealed record DeploymentChanges(bool Code, IReadOnlyList<ChangedSetting>? Settings, IReadOnlyList<ChangedVariable>? Variables);

public sealed record ChangedSetting(string Path, JsonElement? To);

/// <param name="Change">added, changed or removed.</param>
public sealed record ChangedVariable(string Key, string Change);

/// <summary>The first visit to a version, before it goes live (ADR 0105).</summary>
public sealed record DeploymentCheck(IReadOnlyList<CheckedPage>? Pages);

/// <param name="Lines">What the app printed while the page was opened.</param>
public sealed record CheckedPage(string? Path, bool? Broken, IReadOnlyList<string>? Lines);

/// <summary>A line of a deployment's log.</summary>
/// <param name="Seq">Its number: every line has a higher one than the line before.</param>
/// <param name="Stream">build or deploy.</param>
public sealed record DeploymentLine(long Seq, DateTimeOffset Ts, string? Stream, string? Level, string Line);
