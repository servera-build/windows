using System.Globalization;
using Servera.Core.Log;

namespace Servera.Core.Model;

/// <summary>The words in the bar while no project is open.</summary>
public enum HomePlace { Projects, Servers, Settings }

/// <summary>The words in the bar inside a project.</summary>
public enum ProjectPlace { Services, Logs, Health, Settings }

/// <summary>The words in the bar on a service's page. What it is says which of them it has.</summary>
public enum ServicePlace { Overview, Code, Data, Deployments, Backups, Logs, Variables, Settings }

/// <summary>Where someone is in the lines of a log.</summary>
/// <param name="Q">What was searched for.</param>
/// <param name="Span">The span that was chosen; without one, as far back as it needs to go.</param>
/// <param name="Line">The one that is open.</param>
/// <param name="Requests">What the service was asked, instead of what it wrote.</param>
/// <param name="Request">The open request, by its key.</param>
public sealed record LogPlace(string Q = "", LogSpan? Span = null, long? Line = null, bool Requests = false, string? Request = null);

/// <summary>
/// Where a window is, the same in the dashboard and every app: every project, one of them, or one of its services. So a window,
/// a link and a row of what needs someone all say it the same way.
/// </summary>
/// <param name="Environment">The environment in view; without one, the one a project opens with.</param>
/// <param name="Deployment">The one that is open, a step closer than all of the service's deployments.</param>
public sealed record Place(
    HomePlace Home = HomePlace.Projects, Guid? Project = null, Guid? Environment = null, ProjectPlace ProjectPlace = ProjectPlace.Services,
    Guid? Service = null, ServicePlace ServicePlace = ServicePlace.Overview, Guid? Deployment = null)
{
    /// <summary>What a page of lines was asked to show, and which page that is.</summary>
    private (string Page, LogPlace At)? _asked;

    /// <summary>In another environment it is another page: no line of this one is there.</summary>
    private string Here => $"{Environment}/{Service ?? Project}/{(Service == null ? $"{ProjectPlace}" : $"{ServicePlace}")}";

    /// <summary>What the page in view was asked to show. That is this page's alone, and still there when someone comes back to it.</summary>
    public LogPlace Log => _asked is var (page, at) && page == Here ? at : new();

    /// <summary>The page in view shows this.</summary>
    public Place Ask(LogPlace at) => this with { _asked = at == new LogPlace() ? null : (Here, at) };

    /// <summary>
    /// One step back: from a deployment to all of them, from a service to its project, from there to every project. Null where
    /// there is nowhere further back.
    /// </summary>
    public Place? Farther => Deployment != null ? this with { Deployment = null } : Service != null ? LeaveService() : Project != null ? LeaveProject() : null;

    /// <summary>The service's place stays as it was: the page on its way out does not change under the eye.</summary>
    public Place LeaveService() => this with { Service = null, Deployment = null };

    /// <summary>A word of the service in view.</summary>
    public Place In(ServicePlace place) => this with { ServicePlace = place, Deployment = null };

    /// <summary>The place in the project too.</summary>
    public Place LeaveProject() => LeaveService() with { Project = null, Environment = null };

    /// <summary>The words of a service. The first one always answers "is it all right?".</summary>
    /// <param name="code">Its code is written in Servera.</param>
    /// <param name="standby">It follows another database, whose backups are its own.</param>
    public static IReadOnlyList<ServicePlace> Of(string kind, bool code, bool standby) => kind switch
    {
        "bucket" => [ServicePlace.Overview, ServicePlace.Settings],
        "database" when standby => [ServicePlace.Overview, ServicePlace.Data, ServicePlace.Logs, ServicePlace.Settings],
        "database" => [ServicePlace.Overview, ServicePlace.Data, ServicePlace.Backups, ServicePlace.Logs, ServicePlace.Settings],
        _ when code => [ServicePlace.Overview, ServicePlace.Code, ServicePlace.Deployments, ServicePlace.Logs, ServicePlace.Variables, ServicePlace.Settings],
        _ => [ServicePlace.Overview, ServicePlace.Deployments, ServicePlace.Logs, ServicePlace.Variables, ServicePlace.Settings],
    };

    /// <summary>
    /// The place an address of the dashboard names (<c>web/src/app/router.tsx</c>), today's or an earlier version's. A page
    /// that is not here yet leads to the closest one that is.
    /// </summary>
    /// <param name="known">Projects that can be called by their names, and their services too: <c>/projects/shop?service=api</c>.</param>
    public static Place? Of(string address, IReadOnlyList<ProjectSummary>? known = null)
    {
        if (!Uri.TryCreate(new Uri("https://servera.example/"), address, out var uri)) return null;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        switch (parts.FirstOrDefault())
        {
            case null: return new();
            case "projects" when parts.Length == 1: return new();
            case "projects":
                var called = known?.FirstOrDefault(one => one.Name == Uri.UnescapeDataString(parts[1]));
                if ((Guid.TryParse(parts[1], out var id) ? id : called?.Id) is not { } project) return null;
                var place = new Place(Project: project, Environment: Id(uri, "env"), ProjectPlace: parts.ElementAtOrDefault(2) switch
                {
                    "logs" => ProjectPlace.Logs,
                    "health" or "observability" => ProjectPlace.Health,
                    "settings" => ProjectPlace.Settings,
                    _ => ProjectPlace.Services,
                });
                // Under another word it says what an alert is about, and is not what is open.
                if (place.ProjectPlace != ProjectPlace.Services) return place.ProjectPlace == ProjectPlace.Logs ? place.Ask(Lines(uri, service: false)) : place;
                var name = Value(uri, "service");
                if ((Id(uri, "service") ?? called?.Preview?.FirstOrDefault(one => one.Name == name)?.Id) is not { } service) return place;
                var tab = Named(Value(uri, "tab")) ?? (Value(uri, "deployment") != null ? ServicePlace.Deployments : Value(uri, "section") != null ? ServicePlace.Settings : ServicePlace.Overview);
                var there = place with { Service = service, ServicePlace = tab, Deployment = tab == ServicePlace.Deployments ? Id(uri, "deployment") : null };
                return tab == ServicePlace.Logs ? there.Ask(Lines(uri, service: true)) : there;
            case "servers" or "nodes": return new(HomePlace.Servers);
            case "settings" or "agents": return new(HomePlace.Settings);
            default: return null;
        }
    }

    /// <summary>The address of an open line in the dashboard: of its service's log, or of all of the project's.</summary>
    public static string Address(Guid project, Guid? environment, Guid? service, long line) =>
        $"/projects/{project}{(service == null ? "/logs" : "")}?{(environment == null ? "" : $"env={environment}&")}{(service == null ? "" : $"service={service}&tab=logs&")}log={line}";

    private static LogPlace Lines(Uri uri, bool service)
    {
        var q = Value(uri, "q")?.Trim() ?? "";
        // An alert may lead to one class of answers, "5xx": that is what is searched for then.
        if (service && Value(uri, "target") is { } target && (target == "http" || EdgeRequest.Class(target))) return new(q == "" && target != "http" ? target : q, Requests: true, Request: Value(uri, "request"));
        return new(q, LogSpan.Of(Value(uri, "from"), Value(uri, "until")), long.TryParse(Value(uri, "log"), NumberStyles.None, CultureInfo.InvariantCulture, out var line) ? line : null);
    }

    /// <summary>A service's place by the name an address has for it.</summary>
    public static ServicePlace? Named(string? tab) => tab switch
    {
        "overview" or "bucket" or "files" or "metrics" or "terminal" => ServicePlace.Overview,
        "code" => ServicePlace.Code,
        "data" or "database" => ServicePlace.Data,
        "deployments" => ServicePlace.Deployments,
        "backups" => ServicePlace.Backups,
        "logs" => ServicePlace.Logs,
        "variables" => ServicePlace.Variables,
        "settings" => ServicePlace.Settings,
        _ => null,
    };

    private static Guid? Id(Uri uri, string name) => Guid.TryParse(Value(uri, name), out var id) ? id : null;

    private static string? Value(Uri uri, string name)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&'))
        {
            if (part.Split('=', 2) is [var key, { Length: > 0 } value] && key == name) return Uri.UnescapeDataString(value);
        }
        return null;
    }
}
