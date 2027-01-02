using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Log;
using Servera.Core.Model;
using Servera.Log;
using Servera.Look;

namespace Servera.Pages;

/// <summary>What a service was asked through its domains, as it is answered. A request opens beside them, with what the service wrote meanwhile.</summary>
internal sealed partial class RequestsPage : LinesPage
{
    private readonly Installation _installation;
    private readonly OpenProject _project;
    private readonly CanvasService _item;
    private readonly TaskCompletionSource _there = new();
    private RequestFeed? _feed;
    /// <summary>Those that fit the search.</summary>
    private IReadOnlyList<(EdgeRequest Request, LogLine Line)> _shown = Array.Empty<(EdgeRequest, LogLine)>();
    /// <summary>The search they fit.</summary>
    private string? _q;
    /// <summary>The open one stays open when it is no longer kept.</summary>
    private EdgeRequest? _open;

    public RequestsPage(Installation installation, Route route, OpenProject project, CanvasService item) : base(route)
    {
        (_installation, _project, _item) = (installation, project, item);
        var more = Parts.Round(Icons.Ellipsis, "More", filled: true);
        more.Click += (_, _) => Items().ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        Build(item, requests: true, null, null, more);
        Log.Opens = line => Set(At with { Request = line is { } id ? _shown.FirstOrDefault(one => one.Line.Id == id).Request?.Key : null });
        Log.Older = () => _ = _feed?.Older();
    }

    public override Task There => _there.Task;

    public override Task Load() => _feed?.Retry() ?? Task.CompletedTask;

    public override void Leave()
    {
        if (Left) return;
        _feed?.Stop();
        _there.TrySetResult();
        base.Leave();
    }

    protected override void Show(LogPlace at, LogPlace was)
    {
        if (_feed == null)
        {
            _feed = new(_installation.Requests(_item.Service.Id, _project.Environment), far: at.Request != null);
            _feed.Changed += Show;
            _ = _feed.Run();
        }
        Show();
    }

    private void Show()
    {
        if (Left || _feed is not { } feed) return;
        if (feed.All is not { } all)
        {
            if (feed.Failure is { } why) { Instead(why, () => why == LogSource.Away ? new(why, null, ("Try Again", () => _ = feed.Retry())) : new("This could not be read", why, ("Try Again", () => _ = feed.Retry()))); _there.TrySetResult(); }
            else Await();
            Log.Visibility = Visibility.Collapsed;
            return;
        }
        var other = _q != At.Q;
        _q = At.Q;
        var fits = EdgeRequest.Matcher(At.Q);
        _shown = At.Q == "" ? all : all.Where(one => fits(one.Request)).ToArray();
        var any = _shown.Count > 0;
        Instead(any ? null : At.Q != "", () => At.Q != "" ? new("Nothing matches", null, ("Clear Search", () => Set(At with { Q = "" }))) : new("No requests yet"));
        Log.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        var line = At.Request is { } key ? _shown.FirstOrDefault(one => one.Request.Key == key).Line?.Id : null;
        if (any)
        {
            // An open one stays in sight: another search begins where it is.
            if (other) Log.Begin(line);
            (Log.More, Log.Note) = ((feed.More, false), feed.Lost ? "Reconnecting" : feed.Silent > 0 ? $"{Format.Plural(feed.Silent, "server")} did not answer" : null);
            Log.Look = Looks();
            Log.Say(_shown.Select(one => one.Line).ToArray(), EdgeRequest.Words(At.Q));
            Take();
        }
        Log.Open = line;
        // It may be an older one.
        if (At.Request is { } wanted && feed.More && all.All(one => one.Request.Key != wanted)) _ = feed.Older();
        Detail();
        _there.TrySetResult();
    }

    protected override LogLook Looks() => new() { Columns = EdgeRequest.Columns, Wraps = (Kept.Now.Lines ?? new()).Wraps, Fields = false, Most = 6, Dated = true, Stacks = !Wide, Inset = Wide ? 32 : 20 };

    protected override void Detail()
    {
        if (At.Request is not { } key) { _open = null; NoSide(); return; }
        if (_feed?.All is not { } all) return;
        _open = _open?.Key == key ? _open : all.FirstOrDefault(one => one.Request.Key == key).Request;
        // One that is still looked for is not gone.
        if (_open != null || !_feed.More) Side(beside => new RequestDetail(_installation.Logs(_project.Project.Id, _project.Environment, _item.Service.Id), Output, Narrow, () => LetGo(), beside))?.Show(_open);
    }

    /// <summary>A line it wrote, where it stands. The way back comes to the request.</summary>
    private void Output(long line) => Set(new(Line: line), step: true);

    private void Narrow(string word) => Set(At with { Q = LogQuery.Tokens(At.Q).Contains(word) ? At.Q : $"{At.Q} {word}".Trim() });

    private MenuFlyout Items()
    {
        var kept = Kept.Now.Lines ?? new();
        var menu = Parts.Menu();
        var download = Parts.Item("Download…", () => _ = Download());
        download.IsEnabled = _shown.Count > 0;
        menu.Items.Add(download);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Parts.Check("Wrap Lines", kept.Wraps, () => Keep(kept with { Wraps = !kept.Wraps })));
        return menu;
    }

    /// <summary>Those that are shown, as the edge told them.</summary>
    private Task Download()
    {
        var text = string.Join('\n', _shown.Select(one => one.Request.Json.GetRawText()));
        return Files.Save(this, LogFile.Name($"{_item.Service.Name}-requests", DateTimeOffset.Now), "JSON", ".jsonl", "The requests could not be saved", path => File.WriteAllTextAsync(path, text));
    }
}
