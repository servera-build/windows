namespace Servera.Core.Model;

/// <summary>Where a window is, and the ways from there: every link, menu, key and card changes this and nothing else.</summary>
public sealed class Route(Place? start = null)
{
    private const int Most = 60;
    private readonly List<Place> _before = [];
    private readonly List<Place> _after = [];

    public Place Place { get; private set; } = start ?? new();

    /// <summary>The window is somewhere else now. It is told where it was.</summary>
    public event Action<Place>? Changed;

    /// <summary>A window opens here: there is no way to it.</summary>
    public void Start(Place at) => Place = at;

    /// <summary>What a page shows of itself is another now: there is no way back to how it was, and nobody has to go anywhere.</summary>
    public void Settle(Place at) => Place = at;

    public bool CanGoBack => _before.Count > 0;
    public bool CanGoForward => _after.Count > 0;

    /// <summary>Changing only what is in view in a place is a step too.</summary>
    public void Go(Place next)
    {
        if (next == Place) return;
        _before.Add(Place);
        if (_before.Count > Most) _before.RemoveAt(0);
        _after.Clear();
        Arrive(next);
    }

    public void Home(HomePlace to = HomePlace.Projects) => Go(Place.LeaveProject() with { Home = to });

    /// <summary>Going back from a project leads to the projects, wherever it was opened from.</summary>
    public void Open(Guid project, ProjectPlace at = ProjectPlace.Services) => Go(new(Project: project, ProjectPlace: at));

    /// <summary>A service of the project in view.</summary>
    public void OpenService(Guid service, ServicePlace at = ServicePlace.Overview) =>
        Go((Place with { ProjectPlace = ProjectPlace.Services, Service = service }).In(at));

    /// <summary>A deployment of the service in view.</summary>
    public void OpenDeployment(Guid deployment) => Go(Place with { ServicePlace = ServicePlace.Deployments, Deployment = deployment });

    /// <summary>One step back from what is in view, whatever way it was reached.</summary>
    public void Farther() { if (Place.Farther is { } farther) Go(farther); }

    public void Back() => Step(_before, _after);

    public void Forward() => Step(_after, _before);

    private void Step(List<Place> from, List<Place> to)
    {
        if (from.Count == 0) return;
        var next = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Place);
        Arrive(next);
    }

    private void Arrive(Place next)
    {
        var was = Place;
        Place = next;
        Changed?.Invoke(was);
    }
}
