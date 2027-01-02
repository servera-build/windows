using System.Text.Json.Serialization;

namespace Servera.Core.Model;

/// <summary>A project's services and who uses whom: <c>GET /projects/{id}/canvas</c>.</summary>
public sealed record Canvas(IReadOnlyList<CanvasService> Services, IReadOnlyList<Connection>? Connections);

/// <summary><c>From</c> reads a variable that <c>To</c> provides.</summary>
public sealed record Connection(Guid From, Guid To);

/// <param name="Deployment">The one that runs, or the last that did.</param>
/// <param name="Next">A newer one on its way, while that one runs.</param>
/// <param name="CpuPercent">Of one processor, now.</param>
public sealed record CanvasService(
    Service Service, ServiceConfig? Config, ServiceState? State, IReadOnlyList<Domain>? Domains, IReadOnlyList<Volume>? Volumes,
    IReadOnlyList<Attention>? Attention, bool? SettingsChanged, bool? VariablesChanged, int? Changes,
    Deployment? Deployment = null, Deployment? Next = null, double? CpuPercent = null, double? MemoryMB = null, IReadOnlyList<Replica>? Replicas = null)
{
    [JsonIgnore]
    public ServiceState Condition => State ?? new("none", null, null, null);

    /// <summary>The words its page has in the bar.</summary>
    [JsonIgnore]
    public IReadOnlyList<ServicePlace> Places => Place.Of(Service.Kind, Config?.Source?.Type == "code", Service.StandbyOf != null);

    /// <summary>What is deployed: before that, what is saved.</summary>
    private ServiceConfig? Deployed => Deployment is { Status: not "removed", Config: { } runs } ? runs : Config;

    /// <summary>The schedule it runs on: one that is only saved starts nothing yet.</summary>
    [JsonIgnore]
    public string? Schedule => Deployed?.Deploy?.CronSchedule is { Length: > 0 } schedule ? schedule : null;

    /// <summary>A scheduled job that only sends a request. A folder that was deployed over it is none.</summary>
    [JsonIgnore]
    public bool SendsRequest => Deployed?.Source?.Type == "http" && Deployment?.Source?.Upload is null or "";

    /// <summary>A preview is a copy with the same addresses in it: what it would call by itself is somebody's real one.</summary>
    /// <param name="preview">It is in the environment of a pull request.</param>
    public bool OnlyByHand(bool preview) => preview && SendsRequest;

    /// <summary>A function whose instances come and go with its requests.</summary>
    [JsonIgnore]
    public bool Serverless => Config is { Source.Type: "code", Deploy.Scale: not null };

    /// <summary>Its name inside Servera.</summary>
    [JsonIgnore]
    public string PrivateHost => $"{Service.Slug ?? Service.Name.ToLowerInvariant()}.servera.internal";

    /// <summary>The deployment on its way.</summary>
    [JsonIgnore]
    public Deployment? Going => Next ?? (State?.Doing is { Length: > 0 } ? Deployment : null);

    /// <summary>
    /// Beside its state: how long it has been so, or what there is to know instead.
    /// </summary>
    /// <param name="running">How many instances of a function run now, once that is known.</param>
    /// <param name="preview">It is in the environment of a pull request.</param>
    /// <returns>And the exact time, where it leaves that out.</returns>
    public (string Says, string? Exactly)? Aside(DateTimeOffset now, int? running = null, bool preview = false)
    {
        if (Condition.Word.Busy) return Going?.BuildStartedAt is { } began ? (Format.Stopwatch(now - began), null) : null;
        if (Schedule is { } schedule && Condition.Serves) return (OnlyByHand(preview) ? "Only with Run Now in a preview" : Model.Schedule.Words(schedule), null);
        // A function comes and goes with its requests: how long its deployment is live is not how long it runs.
        if (Serverless && Condition.Serves) return running > 1 ? (Format.Plural(running.Value, "instance"), null) : null;
        var since = Condition.Is switch
        {
            "online" => Deployment?.LiveAt ?? Deployment?.StartedAt,
            "down" or "stopped" => Deployment?.FinishedAt ?? Deployment?.UpdatedAt,
            _ => null,
        };
        if (since is not { } at) return null;
        var ago = Format.Ago(at, now);
        return (ago.EndsWith(" ago", StringComparison.Ordinal) ? ago[..^4] : ago, $"Since {Format.DateTime(at)}");
    }

    /// <summary>
    /// The replicas that are not well while the others keep it online, by the number their container's name ends in.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<(int Number, Replica Replica)> Unwell
    {
        get
        {
            if (Serverless || !Condition.Serves || Replicas is not { Count: > 1 } all) return [];
            return [.. all.Select((one, i) => (Number: int.TryParse(one.Name?.Split('-')[^1], out var n) ? n : i, one)).Where(one => !one.one.Well).OrderBy(one => one.Number)];
        }
    }

    /// <summary>
    /// What its page asks a person for. What is only worth doing stands in the list of all of that; but without a source there
    /// is no other way on. An address that does not lead here says so itself.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<Attention> Needs => [.. (Attention ?? []).Where(one => (one.Idea != true || one.Kind == "source") && one.Kind is not ("domain" or "tables"))];

    /// <summary>How many changes wait for the next deploy.</summary>
    [JsonIgnore]
    public int Pending
    {
        get
        {
            int settings = SettingsChanged == true ? 1 : 0, variables = VariablesChanged == true ? 1 : 0;
            return settings + variables > 0 ? Math.Max(Changes ?? 0, settings + variables) : 0;
        }
    }

    /// <summary>
    /// Its addresses as they are shown: own domains that work, then generated ones that work, then the rest, in the order they
    /// were added otherwise.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<Domain> Addresses => [.. (Domains ?? []).OrderBy(d => (d.Kind == "custom" ? 0 : 1) + (d.Serves ? 0 : 2))];

    /// <summary>It is asked through a domain; a database has none.</summary>
    [JsonIgnore]
    public bool IsAsked => Service.Kind != "database" && Domains is { Count: > 0 };

    /// <summary>The address on its card.</summary>
    [JsonIgnore]
    public Domain? Primary => Addresses.FirstOrDefault(d => d.Opens);
}

/// <param name="Slug">Its name in addresses.</param>
/// <param name="StandbyOf">The database it follows.</param>
public sealed record Service(Guid Id, string Name, string Kind, string? Template, string? Icon, double? CanvasX, double? CanvasY, string? Slug = null, Guid? StandbyOf = null);

public sealed record ServiceConfig(ServiceSource? Source, ServiceDeploy? Deploy = null, ServiceNetworking? Networking = null);

/// <param name="Scale">Between how many instances a function goes.</param>
/// <param name="StartArgs">A program and its arguments, run without a shell, in place of a command (ADR 0132).</param>
/// <param name="PreDeployCommand">Runs before a new version starts.</param>
public sealed record ServiceDeploy(
    string? CronSchedule, ServiceLimits? Resources, ServiceScale? Scale, string? StartCommand = null, IReadOnlyList<string>? StartArgs = null, string? PreDeployCommand = null);

public sealed record ServiceScale(int? MinInstances);

/// <summary>The most it may use.</summary>
public sealed record ServiceLimits(double? Cpus, double? MemoryMB);

public sealed record ServiceNetworking(int? Port);

public sealed record Replica(string? Name, string? State, string? Detail, bool? OomKilled, double? MemoryBytes)
{
    [JsonIgnore]
    public bool Well => OomKilled != true && State is "healthy" or "idle";

    /// <summary>What is wrong with it.</summary>
    [JsonIgnore]
    public string Says => string.Join(": ", new[] { OomKilled == true ? "Out of memory" : State is { Length: > 0 } state ? char.ToUpperInvariant(state[0]) + state[1..] : null, Detail }.Where(one => !string.IsNullOrEmpty(one)));
}

public sealed record ServiceSource(string? Type, string? Repo, string? Image, string? Branch = null);

/// <summary>How a service is, as the server says it: no screen works this out for itself.</summary>
/// <param name="Doing">What a newer deployment is doing, if one is on its way.</param>
public sealed record ServiceState(string Is, string? Doing, bool? LastFailed, bool? LastHeld)
{
    /// <summary>Whoever uses it gets an answer.</summary>
    [JsonIgnore]
    public bool Serves => Is is "online" or "scheduled" or "idle" or "asleep";

    /// <summary>What a newer deployment is doing, or how the service is.</summary>
    [JsonIgnore]
    public Word Word => Doing is { Length: > 0 } doing ? Words.Deployment(doing) : Words.Service(Is);
}

public sealed record Domain(string Hostname, string? Kind, DomainDns? Dns)
{
    [JsonIgnore]
    public bool Serves => Dns?.State is "live" or "local" or "proxied";

    /// <summary>One for every name below it is no address by itself.</summary>
    [JsonIgnore]
    public bool Opens => !Hostname.StartsWith("*.", StringComparison.Ordinal);

    /// <summary>Where it opens in the browser.</summary>
    [JsonIgnore]
    public Uri Url => new($"{(Hostname.EndsWith(".localhost", StringComparison.Ordinal) ? "http" : "https")}://{Hostname}");

    /// <summary>What is in the way when it does not serve yet; nothing when it does.</summary>
    [JsonIgnore]
    public Word? Word => Dns?.State switch
    {
        null or "live" or "local" or "unchecked" => null,
        "ready" => new(Dns.Provider == "Cloudflare" ? "Waiting for Cloudflare" : "Waiting for certificate", Tone.Warning, Busy: true),
        "proxied" => new("Behind Cloudflare proxy", Tone.Warning),
        "elsewhere" => new(Dns.Provider is { Length: > 0 } elsewhere ? $"Points to {elsewhere}" : "Points elsewhere", Tone.Warning),
        "missing" => new("No DNS record", Tone.Warning),
        "error" => new("Check failed", Tone.Danger),
        _ => new("Checking…", Tone.Neutral, Busy: true),
    };
}

/// <param name="Provider">Where the name points when it is not here.</param>
public sealed record DomainDns(string? State, string? Provider = null);

public sealed record Volume(Guid? Id, string? Name, string? MountPath);

/// <summary>What works but needs a person.</summary>
/// <param name="Tab">The place of the service it is mended in.</param>
public sealed record Attention(string Title, bool? Broken, bool? Idea, string? Kind = null, string? Detail = null, string? Tab = null, string? Section = null)
{
    /// <summary>Where it is mended, in words.</summary>
    [JsonIgnore]
    public string Where => (Tab, Kind, Section) switch
    {
        ("variables", _, _) => "Variables",
        (_, "port", _) => "Port",
        (_, "secret", _) => "Deployment",
        (_, _, "networking") => "Domains",
        (_, _, "source") => "Source",
        _ => "Settings",
    };

    /// <summary>The place of its service with that.</summary>
    [JsonIgnore]
    public ServicePlace Place => Kind == "secret" ? ServicePlace.Deployments : Enum.TryParse<ServicePlace>(Tab, ignoreCase: true, out var place) ? place : ServicePlace.Settings;
}

/// <summary>One line for each service: <c>GET /projects/{id}/observability</c>.</summary>
public sealed record Observed(IReadOnlyList<ObservedLine>? Series);

public sealed record ObservedLine(string Id, IReadOnlyList<double?>? Values);

[JsonSourceGenerationOptions(System.Text.Json.JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Canvas))]
[JsonSerializable(typeof(Observed))]
[JsonSerializable(typeof(IReadOnlyList<ProjectSummary>))]
[JsonSerializable(typeof(Need))]
[JsonSerializable(typeof(Fact))]
[JsonSerializable(typeof(Me))]
[JsonSerializable(typeof(ResourceMetrics))]
[JsonSerializable(typeof(HttpMetrics))]
[JsonSerializable(typeof(IReadOnlyList<TcpProxy>))]
[JsonSerializable(typeof(ServiceVariables))]
[JsonSerializable(typeof(CronRuns))]
[JsonSerializable(typeof(FunctionActivity))]
[JsonSerializable(typeof(Deployment))]
[JsonSerializable(typeof(IReadOnlyList<Deployment>))]
[JsonSerializable(typeof(IReadOnlyList<DeploymentLine>))]
[JsonSerializable(typeof(WorkspacePeople))]
[JsonSerializable(typeof(OneDeployment))]
public sealed partial class Answers : JsonSerializerContext;
