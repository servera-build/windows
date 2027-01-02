using System.Text.RegularExpressions;

namespace Servera.Core.Model;

/// <summary>Where a deployment that failed is mended.</summary>
public enum FixKind
{
    /// <summary>A place of the service.</summary>
    Place,
    Servers,
    /// <summary>The repositories and registries of the installation, in its settings.</summary>
    Sources,
    Updates,
    /// <summary>The checks of its commit, where the repository is.</summary>
    Checks,
}

/// <summary>What a button beside a failure says, and where it leads.</summary>
/// <param name="Section">Of the settings.</param>
/// <param name="Target">The setting itself.</param>
public sealed record Fix(FixKind Kind, string Label, ServicePlace Place = ServicePlace.Settings, string? Section = null, string? Target = null);

/// <summary>Why a deployment did not make it, or stopped.</summary>
/// <param name="Title">What happened, as a heading: "It ran out of memory".</param>
/// <param name="Detail">What else is known, a sentence.</param>
/// <param name="Line">The app's own words that say why.</param>
/// <param name="Held">Nothing broke: it was not put live, and visitors have the version before (ADR 0105).</param>
public sealed partial record DeployProblem(string Title, string? Detail = null, string? Line = null, Fix? Fix = null, bool Held = false)
{
    public Tone Tone => Held ? Tone.Warning : Tone.Danger;

    /// <summary>What happened and what else is known, in one line.</summary>
    public string Summary => Detail == null ? Title : $"{Title}. {Detail}";

    /// <summary>Why this one did not make it; null where it did, or where nothing went wrong.</summary>
    public static DeployProblem? Of(Deployment one)
    {
        var detail = one.StatusDetail ?? "";
        if (HeldFor(detail) is { } held) return new("Held back", Sentence(held), Telling(one.Check?.Pages?.FirstOrDefault(page => page.Broken == true)?.Lines ?? []), Held: true);
        if (one.Status is not ("failed" or "crashed") && !(one.Status == "skipped" && OfItsChecks().IsMatch(detail))) return null;
        foreach (var (pattern, say) in Rules.All)
        {
            if (pattern.Match(detail) is { Success: true } said) return InItsPlace(say(new(said)), one);
        }
        if (InAFile().Match(detail) is { Success: true } file) return new($"{file.Groups[1].Value} has a mistake", Sentence(file.Groups[2].Value));
        const string failed = "deployment failed: ";
        return new(one.Status == "crashed" ? "It stopped by itself" : "The deployment failed", Sentence(detail.StartsWith(failed, StringComparison.Ordinal) ? detail[failed.Length..] : detail));
    }

    /// <summary>
    /// Why it did not make it in one line, for a row: what the app said itself, else what is known. One that kept running and
    /// was never ready did not say why: its last line may be "Listening on :80". Of one that was held back, that it is not live
    /// comes first.
    /// </summary>
    public static string? Reason(Deployment one) => Of(one) is not { } problem ? null
        : problem is { Line: { } line, Held: false } && !NeverReady().IsMatch(one.StatusDetail ?? "") ? line : problem.Summary;

    /// <summary>
    /// The failure that is still one: the newest, as long as nothing has been live since. An older one is past, however it ended.
    /// </summary>
    /// <param name="all">The newest first.</param>
    public static Deployment? BrokenNow(IEnumerable<Deployment> all) =>
        all.FirstOrDefault(one => one.Status is "active" or "removed" || Of(one) != null) is { } last && Of(last) != null ? last : null;

    /// <summary>
    /// The one in the list that nothing has mended yet. Once its change was put back, a failure is past without another
    /// deployment, and the service is well.
    /// </summary>
    /// <param name="all">The newest first.</param>
    public static Deployment? Unmended(IEnumerable<Deployment> all, CanvasService item) =>
        BrokenNow(all) is { } last && (last.Status == "skipped" || item.Condition.Is == "down" || item.Condition.LastFailed == true) ? last : null;

    /// <summary>It was held back, and visitors still have the version before: nothing newer is live or on its way.</summary>
    public static bool LeftTheOneBefore(Deployment one, CanvasService item) => HeldFor(one.StatusDetail) != null && item.Deployment?.Status == "active"
        && !new[] { item.Deployment, item.Next }.OfType<Deployment>().Any(other => other.CreatedAt > one.CreatedAt && (other.Status is "active" || other is { InProgress: true, Status: not "waiting" }));

    /// <summary>
    /// What a deployment was held back for, from the sentence it ended with: "/checkout answers 500 on the new version". Null for
    /// one that ended in any other way.
    /// </summary>
    public static string? HeldFor(string? detail) => NotSwitched().Match(detail ?? "") is { Success: true } said ? said.Groups[1].Value : null;

    /// <summary>The line that names an error, among what the app printed while a page was opened.</summary>
    public static string? Telling(IReadOnlyList<string> lines) =>
        (lines.FirstOrDefault(line => NamesAnError().IsMatch(line)) ?? lines.FirstOrDefault(line => SoundsLikeOne().IsMatch(line)))?.Trim();

    /// <summary>The server's own words as a sentence.</summary>
    private static string? Sentence(string? text)
    {
        text = DeploymentWords.Upper((text ?? "").Trim());
        return text == "" ? null : ".!?…".Contains(text[^1]) ? text : text + ".";
    }

    /// <summary>
    /// A function is mended in its code, and an image has no build. One that ends at once has an image that does, or a command.
    /// </summary>
    private static DeployProblem InItsPlace(DeployProblem problem, Deployment one)
    {
        var type = one.SourceType;
        if (problem.Fix == Rules.SetStart)
        {
            if (type == "code") return problem with { Fix = Rules.Code };
            if (one.Config?.Deploy is { } deploy && (!string.IsNullOrEmpty(deploy.StartCommand) || deploy.StartArgs?.Count > 0)) return problem with { Fix = Rules.Start };
            return type == "image" ? problem with { Detail = "Nothing in this image keeps running." } : problem;
        }
        // A function that runs while requests come has no restart policy.
        if (problem.Fix == Rules.Restart && one.Config is { Source.Type: "code", Deploy.Scale: not null }) return problem with { Fix = null };
        // The image a request is sent with is Servera's own choice, not the service's.
        if (type == "http" && problem.Fix == Rules.Source) return problem with { Fix = null };
        if (type == "repo" || problem.Fix is not { } fix) return problem;
        // Files deployed from a computer have this one of the build's settings too.
        if (fix.Target == Rules.BuildServer ? type == "" : fix.Section != "build") return problem;
        return problem with { Fix = type == "code" ? Rules.Code : null };
    }

    [GeneratedRegex("^(CI |Servera cannot read)")]
    private static partial Regex OfItsChecks();

    [GeneratedRegex(@"^(\S+\.(?:json|toml|ya?ml)): ([\s\S]+)\z")]
    private static partial Regex InAFile();

    [GeneratedRegex("not healthy before timeout: (?!health command)")]
    private static partial Regex NeverReady();

    [GeneratedRegex(@"^Not switched: ([\s\S]+?)\.?(?: Visitors still have the version before\.)?\z")]
    private static partial Regex NotSwitched();

    [GeneratedRegex(@"^(?:Uncaught )?[\w$.:]*(?:Error|Exception): .")]
    private static partial Regex NamesAnError();

    [GeneratedRegex("error|exception|panic|fatal", RegexOptions.IgnoreCase)]
    private static partial Regex SoundsLikeOne();

    /// <summary>What a pattern caught, by its place; null where that part was not there.</summary>
    private readonly struct Said(Match match)
    {
        public string? this[int at] => match.Groups[at] is { Success: true } part ? part.Value : null;
    }

    /// <summary>
    /// The sentences a deployment ends with (the server's <c>internal/server/deployer.go</c> and <c>internal/agent</c>), and what
    /// each means to a person. The first that fits counts.
    /// </summary>
    private static class Rules
    {
        public const string BuildServer = "build.buildServer";

        private static Fix Settings(string label, string section, string? target = null) => new(FixKind.Place, label, ServicePlace.Settings, section, target);

        public static readonly Fix
            Start = Settings("Change Start Command", "deploy", "deploy.startCommand"), SetStart = Settings("Set Start Command", "deploy", "deploy.startCommand"),
            Restart = Settings("Change Restart Policy", "deploy", "deploy.restartPolicy"),
            Source = Settings("Source Settings", "source"), Code = new(FixKind.Place, "Edit Code", ServicePlace.Code);

        private static readonly Fix
            Build = Settings("Build Settings", "build"), Port = Settings("Change Port", "networking"), Prepare = Settings("Change Pre-Deploy Command", "deploy", "deploy.preDeployCommand"),
            Memory = Settings("Raise Memory", "scale"), Check = Settings("Change Health Check", "deploy", "deploy.healthcheckPath"),
            // Whether it is built on another server is among the settings of its source.
            Away = Settings("Build Settings", "source", BuildServer),
            Variables = new(FixKind.Place, "Edit Variables", ServicePlace.Variables),
            Access = new(FixKind.Sources, "Give Access"), Registries = new(FixKind.Sources, "Sources"),
            Servers = new(FixKind.Servers, "Servers"), Updates = new(FixKind.Updates, "Updates"), Checks = new(FixKind.Checks, "View Checks");

        private static string Exit(string? code) => $"Exit code {code ?? "?"}.";

        /// <summary>A registry that lets nobody without an account pull this often.</summary>
        private static DeployProblem Full(string? registry) => new($"{registry} lets no more be pulled for now", "Wait a while, or give it an account.", Fix: Registries);

        /// <summary>What the app printed last often names what it misses: a variable, or the program it was told to start.</summary>
        private static Fix? Missing(string? line)
        {
            if (line == null) return null;
            bool Has(string pattern, RegexOptions how = RegexOptions.IgnoreCase) => Regex.IsMatch(line, pattern, how | RegexOptions.CultureInvariant);
            if (Has(@"environment variable|\benv(ironment)? var|\bKeyError\b")) return Variables;
            if (Has(@"\b[A-Z][A-Z0-9]*_[A-Z0-9_]+\b", RegexOptions.None) && Has("missing|required|not set|undefined|must be|empty|invalid")) return Variables;
            if (Has("ECONNREFUSED|ENOTFOUND|connection refused|no such host|authentication failed|access denied for user")) return Variables;
            return Has("cannot find module|no such file|command not found|executable file not found|no module named|modulenotfound") ? Start : null;
        }

        public static readonly IReadOnlyList<(Regex Pattern, Func<Said, DeployProblem> Say)> All =
        [
            Rule("^the server's disk is full", _ => new("The server's disk is full", "Make room on it, then deploy again.", Fix: Servers)),
            Rule(@"^the disk of (\S+) is full", m => new($"The disk of {m[1]} is full", "Make room on it, then deploy again.", Fix: Servers)),
            Rule(@"^the disk of the build server (\S+) is full", m => new($"The disk of {m[1]} is full", "Choose a larger kind on the page of its extension, then deploy again.")),
            Rule(@"^(.+?) adds no build server: ([\s\S]*)\z", m => new($"{m[1]} adds no build server", Sentence(m[2]), Fix: Away)),
            Rule("^(.+) did not add a build server within", m => new($"{m[1]} did not add a build server", Fix: Away)),
            Rule("^the build server of (.+) did not connect within", m => new($"The build server of {m[1]} did not connect", Fix: Away)),
            Rule("^there is no build server", _ => new("There is no build server", Fix: Away)),
            Rule("^no build server is online", _ => new("No build server is online", "Deploy again when one is back.", Fix: Away)),
            Rule(@"^no build server has the processor of (\S+) \((\w+)\)", m => new($"No build server fits {m[1]}", $"{m[1]} is {m[2]}.", Fix: Away)),
            Rule(@"^\S+ needs an update before it can build", _ => new("The build server needs an update first", Fix: Updates)),
            Rule(@"^(\S+) does not reach (\S+): ([\s\S]*)\z", m => new($"{m[1]} does not reach {m[2]}", Sentence(m[3]))),
            Rule(@"^copy the image from (\S+): ([\s\S]*)\z", m => new($"The image could not be copied from {m[1]}", Sentence(m[2]))),
            Rule(@"^(\S+): (?:the server is offline|the agent restarted|agent disconnected)", m => new($"{m[1]} does not answer")),
            Rule("""^build failed: .*process "(?:/bin/(?:ba)?sh (?:-o pipefail )?-c )?([\s\S]+?)" did not complete successfully: exit code: (\d+)""",
                m => new("The build failed", m[2] == "137" ? $"“{m[1]}” was killed, usually for lack of memory." : $"“{m[1]}” ended with exit code {m[2]}.", Fix: Build)),
            Rule(@"^build failed: (?:failed to solve: )?([\s\S]*)\z", m => new("The build failed", Sentence(m[1]), Fix: Build)),
            Rule("^railpack could not determine", _ => new("Servera cannot tell how to build this app", "Add a Dockerfile to it, or set its build and start commands.", Fix: Build)),
            Rule(@"^railpack: ([\s\S]*)\z", m => new("The build could not be planned", Sentence(m[1]), Fix: Build)),
            Rule("""^root directory "(.+)" does not exist""", m => new($"There is no folder {m[1]} in the repository", Fix: Source)),
            Rule("""^dockerfile "(.+)" not found""", m => new($"There is no {m[1]} in the repository", Fix: Build)),
            Rule("""^the directory to serve, "(.+)", does not exist""", m => new($"There is no folder {m[1]} to serve", Fix: Build)),
            Rule(@"^cannot access (?:https?://)?(?:github\.com/)?(\S+?)(?:\.git)?: ", m => new("The repository cannot be read", $"{m[1]} is private or does not exist.", Fix: Access)),
            Rule("""^branch, tag or commit "(.+)" not found""", m => new($"There is no branch, tag or commit {m[1]}", Fix: Source)),
            Rule(@"^(.+) is now at (\S+), not the commit (\S+?) this deployment builds", m => new($"{m[1]} has moved on", $"Its newest commit is {m[2]}.")),
            Rule(@"^cannot build \S+: ([\s\S]*)\z", m => new("The repository cannot be built", Sentence(m[1]), Fix: Access)),
            Rule(@"^pull image: (\S+) is private or does not exist", m => new("The image cannot be pulled", $"{m[1]} is private or does not exist.", Fix: Source)),
            Rule(@"^pull image: the registry refused the saved credentials(?: for (\S+?))?[:.,]?(?:\s|\z)",
                m => new($"{(m[1] is { } image ? DeploymentWords.Registry(image) : "The registry")} refused the saved password", Fix: Registries)),
            Rule(@"^pull image: (\S+) has no build for this server's processor", m => new("The image does not run on this server's processor", $"{m[1]} has no build for it.", Fix: Source)),
            Rule(@"^pull image: (?:there is no image|pull) (\S+?):? [\s\S]*(?:: not found|manifest unknown)", m => new($"There is no {DeploymentWords.ImageName(m[1]!)}", Fix: Source)),
            Rule(@"(?i)^pull image: pull (\S+): [\s\S]*(?:toomanyrequests|too many requests|rate limit)", m => Full(DeploymentWords.Registry(m[1]!))),
            Rule("^pull image: (.+?) limits how often images can be pulled", m => Full(m[1])),
            Rule(@"^pull image: (?:pull \S+: )?(?:Error response from daemon: )?([\s\S]*)\z", m => new("The image cannot be pulled", Sentence(m[1]))),
            Rule("""(?i)^pre-deploy command [\s\S]*exec:? "?(?:/bin/)?sh"?(?: failed)?: .*(?:no such file|not found)""",
                _ => new("This image has no shell, so it cannot run a pre-deploy command", Fix: Prepare)),
            Rule(@"^pre-deploy command exited with code (\d+)(?:; it last printed: ([\s\S]+))?",
                m => new("The pre-deploy command failed", m[2] == null ? Exit(m[1]) : null, m[2], Missing(m[2]) ?? Prepare)),
            Rule(@"^resolve variables: ([\s\S]*)\z", m => new("A variable cannot be resolved", Sentence(m[1]), Fix: Variables)),
            Rule(@"^(the start command uses [\s\S]*)\z", m => new("The start command cannot run", Sentence(m[1]), Fix: Variables)),
            // What the server says of a cron job's request (internal/server/cronrequest.go).
            Rule(@"^(the (?:request|header \S+) [\s\S]*)\z", m => new("The request cannot be sent", Sentence(m[1]), Fix: Variables)),
            Rule("^the service has no source", _ => new("There is nothing to deploy yet", "Connect a repository or an image.", Fix: Source)),
            Rule("^the function has no files yet", _ => new("The function has no code yet", Fix: Code with { Label = "Write It" })),
            Rule(@"^preparing the function failed \(exit code (\d+)\)(?:; it last printed: ([\s\S]+))?",
                m => new("The function could not be prepared", m[2] == null ? Exit(m[1]) : null, m[2], Code)),
            Rule("^this server's agent is older than ([^:]+)", _ => new("Its server needs an update first", Fix: Updates)),
            Rule("^the previous deployment did not stop within 2 minutes", _ => new("The previous deployment did not stop", "Its volume can only be used by one at a time.")),
            Rule("^server offline: the (?:server|node) holding this service's volume is offline", _ => new("The server its volume is on does not answer", Fix: Servers)),
            Rule(@"^server offline: ([\s\S]*)\z", m => new("No server could take it", Sentence(m[1]), Fix: Servers)),
            Rule("^(?:deployment failed: )?(?:container was killed: )?out of memory", _ => new("It ran out of memory", Fix: Memory)),
            Rule("""(?i)^deployment failed: [\s\S]*exec:? "?(?:/bin/)?sh"?(?: failed)?: .*(?:no such file|not found)""",
                _ => new("This image has no shell, so it cannot run a start command", Fix: Start)),
            Rule(@"^deployment failed: container exited with code 0\b", _ => new("It finished at once", "Nothing in it keeps running.", Fix: SetStart)),
            Rule(@"^deployment failed: container exited with code (\d+)(?:; it last printed: ([\s\S]+))?",
                m => new("It stopped while starting", m[2] == null ? Exit(m[1]) : null, m[2], Missing(m[2]) ?? (m[1] == "127" ? Start : null))),
            Rule(@"^(?:deployment failed: )?the container could not start: ([\s\S]*)\z", m => new("The container could not start", Sentence(m[1]))),
            Rule(@"^deployment failed: the container crashed (\d+) times while starting(?:; (?:it last printed: ([\s\S]+)|check the deploy logs))?",
                m => new("It keeps stopping while it starts", m[2] == null ? $"{m[1]} times in a row." : null, m[2], Missing(m[2]))),
            Rule(@"^deployment failed: not healthy before timeout: health check (\S+) returned (\d+)(?:; it last printed: ([\s\S]+))?",
                m => new("It never passed its health check", $"{m[1]} answered {m[2]}.", m[3], Check)),
            Rule(@"^deployment failed: not healthy before timeout: health check \S+ Get [^;]*?:(\d+): connect: connection refused(?:; it last printed: ([\s\S]+))?",
                m => new($"Nothing answers on port {m[1]}", Line: m[2], Fix: Port)),
            Rule(@"^deployment failed: not healthy before timeout: health check (\S+?):? ([\s\S]*?)(?:; it last printed: ([\s\S]+))?\z", m =>
            {
                var why = m[2] ?? "";
                var refused = why.Contains("refused", StringComparison.Ordinal);
                var late = why.Contains("timeout", StringComparison.OrdinalIgnoreCase) || why.Contains("deadline", StringComparison.OrdinalIgnoreCase);
                return new($"Nothing answered at {m[1]}", refused ? "Nothing listens on its port." : late ? "It took too long." : Sentence(why), m[3], refused ? Port : Check);
            }),
            Rule(@"^deployment failed: not healthy before timeout: port (\d+) is not accepting[^;]*(?:; it listens on ([\d, ]+))?(?:; it last printed: ([\s\S]+))?",
                m => new($"Nothing answers on port {m[1]}", m[2] is { } there ? $"It listens on {there.Trim()}." : null, m[3], Port)),
            Rule(@"^deployment failed: not healthy before timeout: health command exited with code (\d+)(?:: ([\s\S]+))?",
                m => new("It never passed its health check", m[2] == null ? Exit(m[1]) : null, m[2], Check)),
            Rule(@"^deployment failed: not healthy before timeout: ([\s\S]*?)(?:; it last printed: ([\s\S]+))?\z", m => new("It was not ready in time", Sentence(m[1]), m[2], Check)),
            Rule("^deployment did not become healthy in time", _ => new("It was not ready in time", Fix: Check)),
            Rule(@"^exited with code 0\b", _ => new("It stopped by itself", "It ended without an error, so it was not started again.", Fix: Restart)),
            Rule(@"^exited with code (\d+)", m => new("It stopped by itself", Exit(m[1]))),
            Rule("^not responding to its health check", _ => new("It stopped answering its health check")),
            Rule(@"^CI failed(?:: ([\s\S]+))?\z", m => new("Its checks failed",
                m[1] is { } names ? $"{DeploymentWords.Upper(DeploymentWords.Listed(Regex.Replace(names, @" \([\w ]+\)", "").Split(", ")))} did not pass." : null, Fix: Checks)),
            Rule(@"^CI did not finish within (.+)\z", m => new("Its checks did not finish", $"They had {m[1]}.", Fix: Checks)),
            Rule(@"^Servera cannot read this commit's checks:? ?([\s\S]*)\z", m => new("Its checks cannot be read", Sentence(m[1]), Fix: Access)),
        ];

        private static (Regex, Func<Said, DeployProblem>) Rule(string pattern, Func<Said, DeployProblem> say) => (new(pattern, RegexOptions.CultureInvariant), say);
    }
}
