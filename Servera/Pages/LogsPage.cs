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

/// <summary>
/// The lines of a project's environment, or of one of its services: a search, how much was written when, and the lines
/// themselves, as wide as the window. A line opens beside them.
/// </summary>
internal sealed partial class LogsPage : LinesPage
{
    private readonly Installation _installation;
    private readonly OpenProject _project;
    private readonly CanvasService? _item;
    private readonly IReadOnlyList<CanvasService> _services;
    /// <summary>Something here runs more than once.</summary>
    private readonly bool _replicas;
    private readonly LogSource _source;
    private readonly LogWays _ways;
    private readonly DispatcherTimer _recount = new();
    private readonly LogRange _range;
    private readonly LogHistogram _histogram;
    private TaskCompletionSource _there = new();

    private LogFeed? _feed;
    /// <summary>The lines of the search before stay until the next ones are there.</summary>
    private LogFeed? _seen;
    private IReadOnlyList<string> _fields = Array.Empty<string>();
    /// <summary>What was counted last, and what the bars are of.</summary>
    private object? _counted, _barred;
    private int _count;

    /// <param name="item">The one service it shows.</param>
    public LogsPage(Installation installation, Route route, OpenProject project, CanvasService? item = null) : base(route)
    {
        (_installation, _project, _item) = (installation, project, item);
        _services = project.Canvas.Services.Where(one => one.Service.Kind != "bucket").ToArray();
        _replicas = (item == null ? _services : new[] { item }).Any(one => one.Replicas is { Count: > 1 });
        _source = installation.Logs(project.Project.Id, project.Environment, item?.Service.Id);
        _ways = new(line => Set(At with { Line = line }), filter => Set(At with { Q = LogQuery.Narrowed(At.Q, filter) }), () => Set(At with { Q = "", Span = null }), OpenDeployment, () => LetGo());

        var known = new LogVocabulary(item == null ? _services.Select(one => one.Service.Name).ToArray() : Array.Empty<string>(), Fields, name => View is { } view ? LogQuery.ValuesOf(view.Records, name) : Array.Empty<string>());
        _range = new(span => Set(At with { Span = span, Line = null }));
        // A step of its own, so that Back undoes it.
        _histogram = new(span => { Log.Focus(FocusState.Pointer); Set(new(At.Q, span), step: true); }) { Opacity = 0, IsHitTestVisible = false };
        var more = Parts.Round(Icons.Ellipsis, "More", filled: true);
        more.Click += (_, _) => Items().ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        Build(item, requests: false, known, _histogram, _range, more);

        Log.Opens = line => Set(At with { Line = line });
        Log.Older = () => _ = View?.Older();
        Log.Newer = () => _ = View?.Newer();
        Log.Newest = () => _ = View?.Newest();
        Log.Reading = away => View?.Reading(away);
        _recount.Tick += (_, _) => _ = Count();
        if (item == null) _ = Learn();
    }

    private LogFeed? View => _feed is { Status: LogStatus.Loading } ? _seen ?? _feed : _feed;

    public override Task There => _there.Task;

    public override Task Load()
    {
        Read();
        return There;
    }

    /// <summary>What the search can name before its lines are here.</summary>
    private async Task Learn()
    {
        try { _fields = await _source.Fields(); }
        catch (LogUnread) { }
    }

    public override void Leave()
    {
        if (Left) return;
        _feed?.Stop();
        _seen?.Stop();
        _recount.Stop();
        _histogram.Close();
        _there.TrySetResult();
        base.Leave();
    }

    public override void Dress()
    {
        base.Dress();
        _histogram.Dress();
    }

    // MARK: Where someone is

    protected override void Show(LogPlace at, LogPlace was)
    {
        // An open line stays in sight: another search begins where it is.
        if (_feed == null || (was.Q, was.Span) != (at.Q, at.Span)) Read();
        Log.Open = at.Line;
        Detail();
    }

    private void OpenDeployment(Guid service, Guid deployment)
    {
        Set(At with { Line = null });
        var place = Route.Place;
        Route.Go((place.Service == service ? place : place with { Service = service }).In(ServicePlace.Deployments) with { Deployment = deployment });
    }

    // MARK: What it shows

    private void Read()
    {
        if (_feed != _seen) _feed?.Stop();
        if (_there.Task.IsCompleted) _there = new();
        var feed = new LogFeed(_source, At.Q, At.Span, At.Line);
        _feed = feed;
        feed.Changed += () => Show(feed);
        Show(feed);
        _ = feed.Run();
    }

    private void Show(LogFeed feed)
    {
        if (feed != _feed || Left) return;
        Busy = feed.Status == LogStatus.Loading && _seen != null;
        var other = false;
        if (feed.Status == LogStatus.Ready && _seen != feed)
        {
            _seen?.Stop();
            (_seen, other) = (feed, true);
        }
        else if (feed.Status == LogStatus.Failed)
        {
            if (_seen != feed) _seen?.Stop();
            _seen = null;
            _histogram.Bars = Array.Empty<LogBar>();
        }
        var view = View!;
        _range.Show(view.Span, At.Span != null);
        var any = view.Records.Count > 0;
        (_histogram.Opacity, _histogram.IsHitTestVisible) = (any ? 1 : 0, any);
        if (view.Status == LogStatus.Loading) Await(); else { Instead(view); _there.TrySetResult(); }
        Log.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any)
        {
            if (other) Log.Begin(view.Start);
            (Log.More, Log.Note) = ((view.HasOlder, view.HasNewer), view.Lost ? "Reconnecting" : null);
            Log.Look = Looks();
            Log.Say(view.Lines, view.Words);
            Take();
        }
        Detail();
        Recount(view, any);
    }

    protected override LogLook Looks()
    {
        var kept = Kept.Now.Lines ?? new();
        var columns = new List<LogColumn>();
        if (_item == null && kept.Service) columns.Add(new("service", Math.Min(20, Math.Max(4, _services.Select(one => one.Service.Name.Length).DefaultIfEmpty().Max()))));
        if (_replicas && (_item == null ? kept.Replica : kept.OwnReplica)) columns.Add(new("replica", 3));
        // All of a long message is one press away.
        return new() { Columns = columns, Wraps = kept.Wraps, Fields = kept.Fields, Most = 6, Dated = true, Stacks = !Wide, Inset = Wide ? 32 : 20 };
    }

    private void Instead(LogFeed view)
    {
        (string, Action) clear = ("Clear Search", () => Set(At with { Q = "" })), again = ("Try Again", () => _ = _feed?.Retry());
        var says = view.Status == LogStatus.Failed ? (object)view.Failure : view.Records.Count == 0 ? (view.Q != "", At.Span != null) : null;
        Instead(says, () => says switch
        {
            (string why, true) => new("This search cannot be read", why, clear),
            // Nobody answered: there is no more to say about it.
            (string why, false) when why == LogSource.Away => new(why, null, again),
            (string why, false) => new("This could not be read", why, again),
            (true, bool) => new("Nothing matches", null, clear),
            (false, true) => new("Nothing was written then", null, ("Show the Newest", () => Set(At with { Span = null }))),
            _ => new("Nothing written yet"),
        });
    }

    // MARK: The open line

    protected override void Detail()
    {
        if (At.Line is not { } line) { NoSide(); return; }
        if (Side(beside => new LogDetail(_installation, _project, _item?.Service.Id, _replicas, _source, _ways, beside)) is not { } side) return;
        // One service without a search shows them right beside.
        side.Show(line, Message(line), _item == null || At.Q != "" || !side.Beside, At.Q != "" || At.Span != null);
    }

    /// <summary>The message a line is part of, as far as the list has it.</summary>
    private IReadOnlyList<LogRecord> Message(long line)
    {
        if (View is not { } view) return Array.Empty<LogRecord>();
        for (var i = view.Records.Count - 1; i >= 0; i--) if (view.Records[i].Id == line) return LogMessages.Of(view.Lines).Message(i).Select(one => view.Records[one]).ToArray();
        return Array.Empty<LogRecord>();
    }

    // MARK: How much was written

    /// <summary>The histogram is of the lines on display. What is still written is counted again and again.</summary>
    private void Recount(LogFeed view, bool any)
    {
        var now = (view, view.Span, Wide, any);
        if (now.Equals(_counted)) return;
        _counted = now;
        _recount.Stop();
        if (any) _ = Count();
    }

    private async Task Count()
    {
        _recount.Stop();
        if (Left || View is not { Records.Count: > 0 } view) return;
        var (turn, of, read) = (++_count, (view.Q, view.Span), true);
        IReadOnlyList<LogBar> bars = Array.Empty<LogBar>();
        try { bars = await _source.Bars(view.Q, view.Span, Wide ? 120 : 60); }
        catch (LogUnread) { read = false; }
        if (turn != _count || Left) return;
        // Those of the time before stay until the next time, those of other lines do not.
        if (read || !of.Equals(_barred)) (_histogram.Bars, _barred) = (bars, of);
        if (read && view.Span.Until != null) return;
        var now = DateTimeOffset.Now;
        _recount.Interval = TimeSpan.FromSeconds(!read || now - view.Span.Start(now) <= TimeSpan.FromHours(6) + TimeSpan.FromMinutes(1) ? 10 : 60);
        _recount.Start();
    }

    // MARK: What can be done

    private IReadOnlyList<string> Fields() => _fields.Concat(LogQuery.FieldsOf(View?.Records.TakeLast(500) ?? [])).Distinct().Order(StringComparer.Ordinal).ToArray();

    private MenuFlyout Items()
    {
        var kept = Kept.Now.Lines ?? new();
        var menu = Parts.Menu();
        var download = Parts.Item("Download…", () => _ = Download());
        download.IsEnabled = View is { Records.Count: > 0 };
        menu.Items.Add(download);
        if (_item != null) menu.Items.Add(Parts.Item("Show All Services", () => Route.Go((Route.Place.LeaveService() with { ProjectPlace = ProjectPlace.Logs }).Ask(At))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Parts.Check("Wrap Lines", kept.Wraps, () => Keep(kept with { Wraps = !kept.Wraps })));
        if (_item == null) menu.Items.Add(Parts.Check("Service", kept.Service, () => Keep(kept with { Service = !kept.Service })));
        if (_replicas) menu.Items.Add(_item == null ? Parts.Check("Replica", kept.Replica, () => Keep(kept with { Replica = !kept.Replica })) : Parts.Check("Replica", kept.OwnReplica, () => Keep(kept with { OwnReplica = !kept.OwnReplica })));
        menu.Items.Add(Parts.Check("Fields", kept.Fields, () => Keep(kept with { Fields = !kept.Fields })));
        return menu;
    }

    private async Task Download()
    {
        if (View is not { Records.Count: > 0 } view) return;
        var environment = _project.Project.Environments?.FirstOrDefault(one => one.Id == _project.Environment);
        var name = _item?.Service.Name ?? $"{_project.Project.Name.ToLowerInvariant().Replace(' ', '-')}{(environment == null ? "" : $"-{environment.Name.ToLowerInvariant().Replace(' ', '-')}")}";
        int? total = _histogram.Bars.Count > 0 && (view.Q, view.Span).Equals(_barred) ? _histogram.Bars.Sum(one => one.Total) : null;
        if (await new LogDownload(this, name, _source, view, total).Show() is { } said) Say(said);
    }

    // MARK: What there is room for

    protected override void Fit(double width)
    {
        base.Fit(width);
        if (View is { } view) Recount(view, view.Records.Count > 0);
    }

    public override bool LetGo() => _histogram.Cancel() || base.LetGo();
}
