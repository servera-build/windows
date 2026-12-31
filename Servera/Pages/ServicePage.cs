using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Model;
using Servera.Look;

namespace Servera.Pages;

/// <summary>
/// What a service shows first: how it is, what needs a person, how to reach it, and how much it uses. Everything else has a
/// place of its own.
/// </summary>
internal sealed partial class ServicePage : UserControl
{
    private readonly OpenService _open;
    private readonly CanvasService _item;
    private readonly StateHead _head;
    private readonly List<ServicePart> _parts = [];
    private readonly FunctionRequests? _requests;
    private readonly DispatcherTimer _time = new();

    public ServicePage(Installation installation, Route route, OpenProject project, CanvasService item)
    {
        _item = item;
        var open = _open = new OpenService(installation, project, item);
        _head = new(item.Condition.Word);
        var groups = new StackPanel { Spacing = 40, Children = { _head } };
        if (Needs(route, item) is { Children.Count: > 0 } needs) groups.Children.Add(needs);
        var reach = new ServiceReach(open, () => route.Go(route.Place.In(ServicePlace.Settings)));
        _parts.Add(item.Service.Kind == "database" ? new ConnectionString(open, reach) : reach);
        // Nothing measures the runs of a scheduled job.
        if (item.Schedule != null) _parts.Add(new ServiceRuns(open));
        else if (item.Condition.Serves) _parts.Add(new ServiceUsage(open));
        if (item.Serverless && item.Condition.Serves) _parts.Add(_requests = new(open, () => route.Go(route.Place.In(ServicePlace.Logs))));
        foreach (var part in _parts) groups.Children.Add(part);
        if (Unwell(item) is { Children.Count: > 0 } unwell) groups.Children.Add(unwell);
        Content = new PageColumn(groups);
        SizeChanged += (_, e) => { foreach (var part in _parts) part.Wide = e.NewSize.Width >= PageRoom.Wide; };
        _time.Tick += (_, _) => Tick();
        Loaded += (_, _) => Tick();
        Unloaded += (_, _) => _time.Stop();
        Tick();
    }

    /// <summary>What it shows, asked for once more.</summary>
    public async Task Load()
    {
        await Task.WhenAll(_parts.Select(part => part.Load()));
        Tick();
    }

    private void Tick()
    {
        var now = DateTimeOffset.Now;
        var aside = _item.Aside(now, _requests?.Running, _open.Project.Preview);
        _head.Say(aside?.Says, aside?.Exactly);
        foreach (var part in _parts) part.Tick(now);
        // What goes on is counted by the second, and what is over by the minute.
        _time.Interval = TimeSpan.FromSeconds(_item.Condition.Word.Busy || _parts.Any(part => part.Going) ? 1 : 10);
        if (IsLoaded) _time.Start(); else _time.Stop();
    }

    /// <summary>What is not as it should be, and where that is mended.</summary>
    private static Pane Needs(Route route, CanvasService item)
    {
        var pane = new Pane();
        var state = item.Condition;
        if (state is { LastFailed: true, Doing: null or "", Is: not "down" })
        {
            pane.Add(new Row(state.LastHeld == true ? "The last deployment was held back" : "The last deployment failed", Parts.Dot(Tone.Danger), value: "Deployments", open: () => Go(ServicePlace.Deployments)));
        }
        foreach (var one in item.Needs)
        {
            pane.Add(new Row(one.Title, one.Idea == true ? null : Parts.Dot(Tone.Warning), one.Detail, value: one.Where, open: () => Go(one.Place)));
        }
        return pane;

        void Go(ServicePlace at) => route.Go(route.Place.In(at));
    }

    /// <summary>Only the replicas that are not well, while the others keep it online.</summary>
    private static Pane Unwell(CanvasService item) => new(item.Unwell.Select(one =>
    {
        var (number, replica) = one;
        var starting = replica.State == "starting";
        return new Row($"Replica {number + 1}", Parts.Dot(starting ? Tone.Warning : Tone.Danger), replica.Says, value: starting || replica.MemoryBytes is not { } used ? null : Format.Bytes(used));
    }));
}
