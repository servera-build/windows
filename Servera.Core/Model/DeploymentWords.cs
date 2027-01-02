using System.Text.RegularExpressions;

namespace Servera.Core.Model;

/// <summary>
/// What a deployment says about itself: what was deployed and by whom, how it is, and what it waits for. The list and the page
/// say it with these words, the dashboard with the same (<c>web/src/features/service/deployment.ts</c>).
/// </summary>
public static partial class DeploymentWords
{
    /// <summary>An image as people name it: "postgres:16", "acme/api:2.14.0", without the registry and the digest.</summary>
    public static string ImageName(string reference)
    {
        var halves = reference.Split('@', 2);
        var path = halves[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        var name = string.Join('/', path.Length > 1 && (path[0].AsSpan().ContainsAny('.', ':') || path[0] == "localhost") ? path[1..] : path);
        if (halves.Length == 1 || name.LastIndexOf(':') > name.LastIndexOf('/')) return name;
        var digest = halves[1].Replace("sha256:", "");
        return $"{name}@{digest[..Math.Min(12, digest.Length)]}";
    }

    /// <summary>Where an image comes from: "ghcr.io", or Docker Hub when it names no registry.</summary>
    public static string Registry(string reference)
    {
        var host = reference.Contains('/') ? reference[..reference.IndexOf('/')] : "";
        return (host.AsSpan().ContainsAny('.', ':') || host == "localhost") && host is not ("docker.io" or "index.docker.io") ? host : "Docker Hub";
    }

    private static string? Some(string? text) => string.IsNullOrEmpty(text) ? null : text;

    /// <summary>
    /// Those that read the same as another one: the same image or commit again, by another person or in another way, which tells
    /// them apart. By who it was, not by a name, which may still be on its way.
    /// </summary>
    public static IReadOnlySet<Guid> Alike(IReadOnlyList<Deployment> all) => all.GroupBy(one => one.Title($"{one.TriggeredBy}", all))
        .Where(same => same.DistinctBy(one => one.Who($"{one.TriggeredBy}")).Skip(1).Any()).SelectMany(same => same.Select(one => one.Id)).ToHashSet();

    extension(Deployment of)
    {
        /// <summary>Its commit, when it was built from one.</summary>
        public string? Commit => Some(of.Source?.Commit);

        internal string SourceType => of.Config?.Source?.Type ?? (of.Commit != null ? "repo" : "");

        /// <summary>It was made of a folder sent from a computer.</summary>
        private bool Sent => Some(of.Source?.Upload) != null;

        /// <summary>The image it runs, in full, when it was not built.</summary>
        public string? Pulled => of.Commit == null && !of.Sent && of.SourceType is "image" or "" ? Some(of.Source?.Image) ?? Some(of.Config?.Source?.Image) ?? Some(of.Image) : null;

        /// <summary>
        /// What tells it from the one before it: the note of the changes it brought, else its commit or its image where that is
        /// another one, else what else it changed. One that changed nothing, or of which nobody knows, is told by how it came
        /// about. One that puts an older one back is called after that one, or after its time when it was sent without words of
        /// its own.
        /// </summary>
        /// <param name="person">Who asked for it, where that is somebody else.</param>
        /// <param name="known">Where the one that is put back is looked for.</param>
        public string Title(string? person, IReadOnlyList<Deployment>? known = null)
        {
            if (of.Source?.PutBack == null) return of.OwnTitle(person);
            var back = of.PutsBack(known ?? []);
            // "Put back: server.js changed" would say the opposite of what it did.
            return $"Put back: {(back is { NamedByServera: true } ? Format.DayTime(back.CreatedAt) : (back ?? of).OwnTitle(null))}";
        }

        /// <summary>Files sent without a word are called after what they changed: "server.js changed", "3 files changed", "Uploaded".</summary>
        private bool NamedByServera => of.Sent && FilesChanged().IsMatch(of.Source?.Message ?? "");

        private string OwnTitle(string? person)
        {
            if (Some(of.ChangeMessage) is { } note) return note;
            if (of.Changes is { Code: false } changes && of.Trigger != "push" && changes.Settings?.Any(one => one.Path == "source.image") != true)
            {
                return Some(Said(changes)) ?? of.Act(person);
            }
            // Every version of a function was called "Function code" once.
            if (Some(of.Source?.Message?.TrimStart('\n').Split('\n')[0].Trim()) is { } subject and not "Function code") return subject;
            if (of.Commit is { } commit) return $"Commit {Short(commit)}";
            if (of.Pulled is { } image) return ImageName(image);
            return of.SourceType == "code" && of.Changes?.Code == true ? "Code changed" : of.Act(person);
        }

        /// <summary>The deployment this one puts back, however often it was put back already, as far as it is known.</summary>
        private Deployment? PutsBack(IReadOnlyList<Deployment> known)
        {
            Deployment? back = null;
            var seen = new HashSet<Guid> { of.Id };
            for (var next = of.Source?.PutBack; next is { } id && seen.Add(id) && known.FirstOrDefault(one => one.Id == id) is { } found; next = found.Source?.PutBack) back = found;
            return back;
        }

        /// <summary>What tells one that brought nothing new: "Redeploy by Ada Lovelace". It is the same from the start to the end.</summary>
        private string Act(string? person)
        {
            var act = of.Trigger switch { "redeploy" => "Redeploy", "manual" or "cli" => "Deployment", _ => null };
            return act == null ? of.Who(person) : person == null ? act : $"{act} by {person}";
        }

        /// <summary>Who it was, where that says more than its title and its time: somebody else, or Servera itself.</summary>
        public string? ByWhom(string? person) => of.Who(person) is var who && (who.Contains(" by ") || OfItself(of.Trigger)) ? who : null;

        /// <summary>"Pushed by Ada Lovelace", or what started it when nobody did.</summary>
        /// <param name="person">Who asked for it, where that is somebody else.</param>
        public string Who(string? person)
        {
            var verb = of.Trigger switch
            {
                "manual" or "cli" => "Deployed",
                "push" => "Pushed",
                "create" => "Created",
                "import" => "Imported",
                "redeploy" => "Redeployed",
                "rollback" or "undelete" => "Put back",
                "config" => "Changed",
                "move" => "Moved",
                "move-rollback" => "Moved back",
                "image-update" => "Updated",
                _ => null,
            };
            if (verb != null && Some(of.Trigger == "push" ? of.Source?.AuthorName : person) is { } name) return $"{verb} by {name}";
            return OfItself(of.Trigger) || verb == null ? Upper(Began(of.Trigger)) : verb;
        }

        private string? Repo => Some(of.Source?.Repo) ?? Some(of.Config?.Source?.Repo);

        public string? Branch => Some(of.Source?.Branch) ?? Some(of.Config?.Source?.Branch);

        /// <summary>"acme/storefront" where the repository is GitHub's.</summary>
        private string? GitHub => of.Repo is { } repo && OnGitHub().IsMatch(repo) ? Bare(repo).Replace("https://github.com/", "") : null;

        /// <summary>Which kind of server the repository is on, where its address says so.</summary>
        private string? Provider
        {
            get
            {
                if (of.GitHub != null) return "github";
                // Only what a browser opens: an address comes from whoever set up the service.
                if (!Uri.TryCreate(of.Repo, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http")) return null;
                if (uri.Host == "codeberg.org") return "forgejo";
                var names = uri.Host.Split('.', '-');
                return new[] { "gitlab", "forgejo", "gitea" }.FirstOrDefault(names.Contains);
            }
        }

        /// <summary>Where its commit can be read, on servers whose address says which kind they are.</summary>
        public Uri? CommitUrl => of.Commit is not { } commit || of.Repo is not { } repo ? null : of.Provider switch
        {
            "github" => Link($"https://github.com/{of.GitHub}/commit/{commit}"),
            "gitlab" => Link($"{Bare(repo)}/-/commit/{commit}"),
            "gitea" or "forgejo" => Link($"{Bare(repo)}/commit/{commit}"),
            _ => null,
        };

        /// <summary>Where the checks of its commit are.</summary>
        public Uri? ChecksUrl => of.CommitUrl is { } commit ? of.Provider switch
        {
            "github" => Link($"{commit}/checks"),
            "gitlab" => Link($"{commit}/pipelines"),
            _ => commit,
        } : null;

        /// <summary>Whose commit it is and where, where the line beside it says who deployed it.</summary>
        public string CommitHint
        {
            get
            {
                var place = Scheme().Replace(of.GitHub ?? of.Repo ?? "", "");
                return of.Trigger != "push" && Some(of.Source?.AuthorName) is { } author ? $"{place}, by {author}" : place;
            }
        }

        private string Detail => of.StatusDetail ?? "";

        private bool EndedByHand => of is { Status: "removed", StatusDetail: "stopped by user" };

        /// <summary>Stopped by a person, and nothing took its place since: it is still the service's own.</summary>
        public bool IsStopped(CanvasService item) => of.EndedByHand && item.Deployment?.Id == of.Id;

        /// <summary>Whether it served once.</summary>
        public bool WasLive => of.LiveAt != null || of is { Status: "removed", StartedAt: not null };

        /// <summary>"Live", "Building", "Failed"; "Stopped" while the service is stopped with it.</summary>
        public Word Word(CanvasService item) => of.IsStopped(item) ? Words.Service("stopped") : Words.Deployment(of.Phase);

        /// <summary>An image is not built, nor what sends a request; what was sent from a computer is, whatever the service has as its source.</summary>
        internal bool Fetched => of.SourceType is "image" or "http" && !of.Sent;

        private string Phase
        {
            get
            {
                if (of.Status != "building") return of.Status;
                // It has no place on a build server yet, so nothing is built.
                if (of.Detail.StartsWith("Waiting for ", StringComparison.Ordinal)) return "queued";
                return of.Pulled != null || of.Fetched && of.Commit == null ? "deploying" : of.Status;
            }
        }

        /// <summary>What its clock counts from: the build's start, or the wait before it.</summary>
        public DateTimeOffset RunningSince => of.BuildStartedAt ?? of.CreatedAt;

        /// <summary>What else its word leaves open: "for a newer one", "live for 20 hr", or when it crashed.</summary>
        public string? Aside(DateTimeOffset now)
        {
            switch (of.Status)
            {
                case "crashed": return (of.UpdatedAt ?? of.FinishedAt) is { } at ? Format.Ago(at, now) : null;
                case "cancelled": return of.Detail.Contains("superseded", StringComparison.OrdinalIgnoreCase) ? "for a newer one" : null;
                case "skipped": return of.Detail.Contains("newer commit", StringComparison.OrdinalIgnoreCase) ? "for a newer commit" : null;
                case "removed":
                    if (of.Detail.StartsWith("moving to ", StringComparison.Ordinal)) return $"to move to {of.Detail[10..]}";
                    if (of.Detail != "" && !of.EndedByHand && !of.Detail.StartsWith("replaced by a newer", StringComparison.Ordinal)) return of.Detail;
                    return of.LiveAt is { } live && (of.UpdatedAt ?? of.FinishedAt) is { } end && end >= live ? $"live for {Format.Duration(end - live)}" : null;
                default: return null;
            }
        }

        /// <summary>The port nothing listens on, while it waits for one.</summary>
        public string? SilentPort => Silent().Match(of.Detail) is { Success: true } said ? said.Groups[1].Value + said.Groups[2].Value : null;

        /// <summary>
        /// What it waits for or has found so far: the names of its checks alone, since its word says that it waits; "Waiting for
        /// Postgres"; "Port 9999 does not answer"; "Copying the data to hel1-b: 72 MB of 118 MB".
        /// </summary>
        public string? WaitsFor
        {
            get
            {
                if (!of.InProgress || of.Detail == "") return null;
                if (of.Status == "waiting" && of.Detail.StartsWith("Waiting for ", StringComparison.Ordinal))
                {
                    return of.Detail[12..] is var names && names is "CI" or "Checks" ? null : Upper(Listed(names.Split(", ")));
                }
                if (of.SilentPort is { } port) return $"Port {port} does not answer";
                if (Checked().Match(of.Detail) is { Success: true } check)
                {
                    return check.Groups[2].Success ? $"{check.Groups[1].Value} answers {check.Groups[2].Value}" : $"{check.Groups[1].Value} does not answer";
                }
                // Its steps say so already, and when it is checked that is over.
                return of.Detail == "starting containers" ? null : Upper(of.Detail);
            }
        }

        /// <summary>How much of the data has moved, 0 to 1.</summary>
        public double? Moved
        {
            get
            {
                if (Moving().Match(of.Detail) is not { Success: true } said) return null;
                var (done, total) = (Size(1), Size(3));
                return total > 0 ? Math.Min(1, done / total) : null;

                double Size(int at) => double.TryParse(said.Groups[at].Value, System.Globalization.CultureInfo.InvariantCulture, out var n)
                    ? n * Math.Pow(1024, Math.Max(0, Array.IndexOf(["B", "KB", "MB", "GB", "TB"], said.Groups[at + 1].Value))) : 0;
            }
        }
    }

    /// <summary>"a, b and c".</summary>
    internal static string Listed(IReadOnlyList<string> names) => names.Count < 2 ? string.Concat(names) : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";

    internal static string Upper(string text) => text == "" ? "" : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>A commit as people write it.</summary>
    public static string Short(string commit) => commit[..Math.Min(7, commit.Length)];

    /// <summary>What a deployment of the same code changed: "Port 9999", "GREETING added, Replicas 3", "Port 9999 and 3 more".</summary>
    private static string Said(DeploymentChanges changes)
    {
        var all = (changes.Settings ?? []).Select(one =>
        {
            var name = ChangeWords.Label(one.Path);
            if (ChangeWords.Value(one.Path, one.To) is not { } value)
            {
                // "Replicas 1", where what it falls back to is a figure.
                return ChangeWords.Unset(one.Path) is var unset && char.IsAsciiDigit(unset[0]) ? $"{name} {unset}" : $"{name} removed";
            }
            value = Breaks().Replace(value.Trim(), " ");
            // A longer one is not read in a title.
            return value.Length > 32 ? $"{name} changed" : one.To?.ValueKind == System.Text.Json.JsonValueKind.Number ? $"{name} {value}" : $"{name}: {value}";
        }).Concat((changes.Variables ?? []).Select(one => $"{one.Key} {(one.Change == "removed" ? "deleted" : one.Change)}")).ToArray();
        return all.Length > 2 ? $"{all[0]} and {all.Length - 1} more" : string.Join(", ", all);
    }

    /// <summary>These say more without a person than their verb alone does.</summary>
    private static bool OfItself(string? trigger) => trigger is "config" or "move" or "move-rollback" or "image-update";

    private static string Began(string? trigger) => trigger switch
    {
        "manual" => "deployed by hand",
        "config" => "after a settings change",
        "move" => "moved to another server",
        "move-rollback" => "moved back to its server",
        "image-update" => "to a newer image",
        "image-auto-update" => "to a newer image, in its update window",
        "restore" => "restored after a failed deployment",
        "rebuild" => "by a database rebuild",
        "failover" => "took over after its server was lost",
        "standby-follow" => "to follow its database",
        "schedule" => "on schedule",
        "data-import" => "after its data was imported",
        "password-rotation" => "after a password change",
        "bucket-credentials" => "after new bucket credentials",
        "bucket-recreated" => "after its bucket was recreated",
        _ => trigger ?? "",
    };

    private static string Bare(string repo) => repo.EndsWith(".git", StringComparison.Ordinal) ? repo[..^4] : repo;

    private static Uri? Link(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri : null;

    [GeneratedRegex(@"^Uploaded\b|^\d+ files changed\z|^(\S+|.+\.\w+) (changed|added|deleted)\z")]
    private static partial Regex FilesChanged();

    [GeneratedRegex(@"github\.com|^[\w.-]+/[\w.-]+\z")]
    private static partial Regex OnGitHub();

    [GeneratedRegex("^https?://")]
    private static partial Regex Scheme();

    [GeneratedRegex(@"\s*[\r\n]+\s*")]
    private static partial Regex Breaks();

    [GeneratedRegex(@"^(?:port (\d+) is not accepting|health check .*:(\d+): connect: connection refused)")]
    private static partial Regex Silent();

    [GeneratedRegex(@"^health check (\S+?):? (?:returned (\d+)|.*)")]
    private static partial Regex Checked();

    [GeneratedRegex(@"([\d.]+) (bytes|[KMGT]?B) of ([\d.]+) (bytes|[KMGT]?B)")]
    private static partial Regex Moving();
}
