using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Servera.Core.Frame;
using Servera.Core.Model;
using Servera.Frame;
using Servera.Look;
using Servera.Map;

namespace Servera.Pages;

/// <summary>A project: what its words lead to. A service comes closer out of its card on the map.</summary>
internal sealed partial class ProjectPage : UserControl
{
    private readonly Installation _installation;
    private readonly Route _route;
    private readonly OpenProject _project;
    private readonly double? _scaling;
    private readonly Approach _approach = new();
    private ProjectPlace? _behind;
    /// <summary>What the page in front shows.</summary>
    private (Guid Service, ServicePlace Place, Guid? Deployment, bool Requests)? _front;
    /// <summary>All of them, as they were left for one of them.</summary>
    private DeploymentsPage? _deployments;
    private int _step;

    /// <param name="scaling">The map drawn as at this scaling, whatever the screen's is.</param>
    public ProjectPage(Installation installation, Route route, OpenProject project, double? scaling)
    {
        (_installation, _route, _project, _scaling) = (installation, route, project, scaling);
        Content = _approach;
    }

    public MapView? Map => (_approach.Stage.Page as MapPage)?.Map;

    public OpenProject Open => _project;

    public bool Shows(Guid project, Guid? environment) => (_project.Project.Id, _project.Environment) == (project, environment);

    public void Dress()
    {
        if (Map is { } map) map.Dark = Inks.Dark;
        foreach (var page in _approach.Pages) { if (page is DeploymentPage deployment) deployment.Dress(); else if (page is LinesPage lines) lines.Dress(); }
    }

    /// <summary>The page in view.</summary>
    private FrameworkElement? InView => _approach.Open == null ? _approach.Stage.Page : _approach.Open.Pages.Page;

    /// <summary>The keys lead to the search of the page in view.</summary>
    public void Search()
    {
        if (InView is DeploymentPage deployment) deployment.Search(); else if (InView is LinesPage lines) lines.Search();
    }

    /// <summary>What is marked or open in the page in view is let go before the page is left.</summary>
    /// <returns>Whether there was any of it.</returns>
    public bool LetGo() => InView switch { DeploymentPage deployment => deployment.LetGo(), LinesPage lines => lines.LetGo(), _ => false };

    /// <summary>What is in view is asked for once more.</summary>
    public void Refresh()
    {
        foreach (var page in _approach.Pages) _ = page switch { ServicePage one => one.Load(), DeploymentsPage all => all.Load(), DeploymentPage one => one.Load(), LinesPage lines => lines.Load(), _ => Task.CompletedTask };
    }

    /// <param name="atOnce">It opens there, without the way to it.</param>
    public async void Show(Place place, bool atOnce)
    {
        if (_behind != place.ProjectPlace)
        {
            // Under a service nobody sees it change.
            FrameworkElement behind = place.ProjectPlace switch
            {
                ProjectPlace.Services => new MapPage(NewMap()),
                ProjectPlace.Logs => new LogsPage(_installation, _route, _project),
                _ => EmptyPage.Coming(place.ProjectPlace.ToString()),
            };
            _approach.Turn(behind, fades: _behind != null && _approach.Open == null);
            _behind = place.ProjectPlace;
            // A card has to be there for its page to grow out of it.
            if (place.Service != null && !atOnce) _approach.UpdateLayout();
        }
        if (place.Service is not { } id)
        {
            (_approach.Stage.Page as LinesPage)?.Show(place.Log);
            _step++;
            _deployments = null;
            _approach.Leave();
            return;
        }
        var view = _approach.Come(id, atOnce);
        var item = _project.Service(id);
        var at = item == null ? ServicePlace.Overview : ServiceBrief.Of(item).In(place.ServicePlace);
        var step = ++_step;
        var deployment = at == ServicePlace.Deployments ? place.Deployment : null;
        var log = place.Log;
        // One that nobody asks has no requests to show.
        if (log.Requests && item?.IsAsked != true) log = new();
        // Also when it was on its way back and is turned around.
        if (view.Pages.Page != null && _front == (id, at, deployment, log.Requests)) { (view.Pages.Page as LinesPage)?.Show(log); return; }
        // The ground begins to open at once, whatever there is to do for the page.
        if (view.Pages.Page == null && !atOnce) await Motion.Seen();
        var page = await Page(item, at, deployment, log);
        // Someone went on before it was there.
        if (step != _step) { (page as DeploymentPage)?.Leave(); (page as LinesPage)?.Leave(); return; }
        var was = _front;
        _front = (id, at, deployment, log.Requests);
        _deployments = page as DeploymentsPage ?? (deployment != null ? _deployments : null);
        // Between what it writes and what it is asked, all but the lines stays as it is.
        if (page is LinesPage next && view.Pages.Page is LinesPage before) { next.Follow(before); view.Pages.Turn(page, fades: false); } else view.Turn(page);
        // The keys go on where they were.
        if (page is DeploymentsPage all && was is { Deployment: { } left } && was.Value.Service == id) { all.UpdateLayout(); all.Take(left); }
    }

    private async Task<FrameworkElement> Page(CanvasService? item, ServicePlace at, Guid? deployment, LogPlace log)
    {
        if (item == null) return new EmptyPage("This service is not here", "It was deleted, or it runs in another environment.", ("Back to the Project", _route.Farther));
        if (at == ServicePlace.Deployments)
        {
            if (deployment == null && _deployments?.Service == item.Service.Id) return _deployments;
            var open = new OpenService(_installation, _project, item);
            if (deployment is { } id)
            {
                var one = new DeploymentPage(open, _route, id);
                await Task.WhenAny(one.Load(), Task.Delay(200));
                return one;
            }
            var all = new DeploymentsPage(open, _route);
            await Task.WhenAny(all.Load(), Task.Delay(200));
            return all;
        }
        if (at == ServicePlace.Logs)
        {
            LinesPage lines = log.Requests ? new RequestsPage(_installation, _route, _project, item) : new LogsPage(_installation, _route, _project, item);
            lines.Turned = () => Show(_route.Place, atOnce: false);
            lines.Show(log);
            await Task.WhenAny(lines.There, Task.Delay(200));
            return lines;
        }
        // A bucket's says other things.
        if (at != ServicePlace.Overview || item.Service.Kind == "bucket") return EmptyPage.Coming(at.ToString());
        var page = new ServicePage(_installation, _route, _project, item);
        // Most of the time it is all there before the ground has opened, and nothing comes in later.
        await Task.WhenAny(page.Load(), Task.Delay(200));
        return page;
    }

    private MapView NewMap() => new(_project.Scene, Inks.Dark, _scaling)
    {
        Room = width => width < PageRoom.Wide ? new(16, BarRoom.Depth(width) + 32, 16, 80) : new(24, BarRoom.Depth(width) + 32, 24, 92),
        Opens = id => _route.OpenService(id),
    };
}
