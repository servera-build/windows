using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Servera.Core.Log;
using Servera.Core.Map;
using Servera.Core.Model;

namespace Servera;

/// <summary>A project in one of its environments, as its pages have it.</summary>
internal sealed record OpenProject(ProjectSummary Project, Guid? Environment, Canvas Canvas, MapScene Scene)
{
    /// <summary>It is the environment of a pull request.</summary>
    public bool Preview => Project.Environments?.FirstOrDefault(one => one.Id == Environment)?.Preview == true;

    public CanvasService? Service(Guid id) => Canvas.Services.FirstOrDefault(one => one.Service.Id == id);
}

/// <summary>What every page of an installation shares. For now it is the demo, which is asked as an installation is.</summary>
internal sealed class Installation
{
    private readonly HttpClient _http = new(new DemoHandler(new Demo(typeof(Installation).Assembly.GetManifestResourceStream("demo.json")!))) { BaseAddress = new(Demo.Address, "/api/v1/") };
    private readonly Dictionary<Guid, Dictionary<Guid, string>> _people = [];

    /// <summary>Every project the person can see.</summary>
    public IReadOnlyList<ProjectSummary> Projects { get; private set; } = [];
    /// <summary>What needs someone, or null until it is known.</summary>
    public NeedsList? Needs { get; private set; }
    public Me? Me { get; private set; }

    public ProjectSummary? Project(Guid? id) => Projects.FirstOrDefault(one => one.Id == id);

    public async Task Load()
    {
        Projects = await _http.GetFromJsonAsync("projects", Answers.Default.IReadOnlyListProjectSummary) ?? [];
        Me = await _http.GetFromJsonAsync("me", Answers.Default.Me);
        Needs = NeedsList.Read(await _http.GetStringAsync("needs"));
    }

    /// <summary>The environment in view, also where the place does not name it.</summary>
    public Guid? In(Place place) => place.Environment ?? Project(place.Project)?.Environments?.FirstOrDefault()?.Id;

    /// <summary>The project in view, with all that its pages need. One that was asked for is that only when it is shown.</summary>
    public OpenProject? InView { get; set; }

    /// <summary>The services beside each other in a project, or in what the list of projects knows of it.</summary>
    public IReadOnlyList<ServiceBrief> Services(Place place)
    {
        if (InView is { } open && open.Project.Id == place.Project && open.Environment == In(place)) return open.Canvas.Services.Select(ServiceBrief.Of).ToArray();
        var project = Project(place.Project);
        // The list knows the environment a project opens with.
        return project != null && In(place) == project.Environments?.FirstOrDefault()?.Id ? (project.Preview ?? []).Select(ServiceBrief.Of).ToArray() : [];
    }

    public ServiceBrief? Service(Place place) => Services(place).FirstOrDefault(one => one.Id == place.Service);

    /// <param name="services">So many services instead of the project's own.</param>
    public async Task<OpenProject> Open(ProjectSummary project, Guid? environment, int? services = null)
    {
        var canvas = await _http.GetFromJsonAsync($"projects/{project.Id}/canvas?environment={environment}", Answers.Default.Canvas);
        return new(project, environment, canvas!, await Scene(project, environment, canvas!, services));
    }

    /// <summary>What a service answers about itself, or null when it does not.</summary>
    /// <param name="what">"metrics?since=24h".</param>
    public async Task<T?> Ask<T>(Guid service, string what, Guid? environment, JsonTypeInfo<T> type) where T : class
    {
        try { return await _http.GetFromJsonAsync($"services/{service}/{what}{(what.Contains('?') ? '&' : '?')}environment={environment}", type); }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException) { return null; }
    }

    /// <summary>A deployment as it goes, with its log.</summary>
    public DeploymentStream Deployment(Guid id) => new(_http, id);

    /// <summary>The lines of a project's environment, or of one of its services.</summary>
    public LogSource Logs(Guid project, Guid? environment, Guid? service) => new(_http, project, environment, service);

    /// <summary>What a service is asked through its domains.</summary>
    public RequestSource Requests(Guid service, Guid? environment) => new(_http, service, environment);

    /// <summary>Its address in the dashboard.</summary>
    public Uri Address => Demo.Address;

    /// <summary>What the others in a workspace are called, by their numbers. The person themself is not among them.</summary>
    public async Task<Dictionary<Guid, string>> People(Guid workspace)
    {
        if (_people.TryGetValue(workspace, out var known)) return known;
        try
        {
            var people = await _http.GetFromJsonAsync($"workspaces/{workspace}/members", Answers.Default.WorkspacePeople);
            return _people[workspace] = (people?.Members ?? []).Where(one => one.UserId != Me?.User.Id && one.Name is { Length: > 0 }).DistinctBy(one => one.UserId).ToDictionary(one => one.UserId, one => one.Name!);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException) { return []; }
    }

    private async Task<MapScene> Scene(ProjectSummary project, Guid? environment, Canvas canvas, int? services)
    {
        var observed = await _http.GetFromJsonAsync($"projects/{project.Id}/observability?environment={environment}&metric=requests&since=1h", Answers.Default.Observed);
        var pulses = MapScene.Pulses(observed);
#if DEBUG || MEASURE
        if (services is { } count) return Map.ManyServices.Scene(canvas, pulses, count);
#endif
        return new MapScene(canvas, pulses);
    }
}
