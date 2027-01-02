using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Log;
using Servera.Core.Model;
using Servera.Log;
using Servera.Look;
using Canvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace Servera.Pages;

/// <summary>
/// The lines of a project's environment, or of one of its services: a search, how much was written when, and the lines
/// themselves, as wide as the window. A line opens beside them.
/// </summary>
internal sealed partial class LogsPage : UserControl
{
    /// <summary>From here on the open line has room beside the others.</summary>
    private const double Roomy = 1000;
    private readonly Installation _installation;
    private readonly Route _route;
    private readonly OpenProject _project;
    private readonly CanvasService? _item;
    private readonly IReadOnlyList<CanvasService> _services;
    /// <summary>Something here runs more than once.</summary>
    private readonly bool _replicas;
    private readonly LogSource _source;
    private readonly LogWays _ways;
    private readonly DispatcherTimer _late = new() { Interval = TimeSpan.FromMilliseconds(200) }, _recount = new();

    private readonly LogSearch _search;
    private readonly LogRange _range;
    private readonly Button _more = Parts.Round(Icons.Ellipsis, "More", filled: true);
    private readonly LogTools _tools;
    private readonly LogHistogram _histogram;
    private readonly LogView _log = new();
    /// <summary>What stands in the place of the lines while there are none.</summary>
    private readonly Grid _instead = new();
    private readonly Grid _body = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
    private readonly Grid _all;
    private LogDetail? _detail;
    private TaskCompletionSource _there = new();

    private LogPlace _at = new();
    private LogFeed? _feed;
    /// <summary>The lines of the search before stay until the next ones are there.</summary>
    private LogFeed? _seen;
    private IReadOnlyList<string> _fields = Array.Empty<string>();
    /// <summary>What is said instead of lines, and what was counted last.</summary>
    private object? _says, _counted;
    private int _count;
    private bool _taken, _left;

    /// <param name="item">The one service it shows.</param>
    public LogsPage(Installation installation, Route route, OpenProject project, CanvasService? item = null)
    {
        (_installation, _route, _project, _item) = (installation, route, project, item);
        _services = project.Canvas.Services.Where(one => one.Service.Kind != "bucket").ToArray();
        _replicas = (item == null ? _services : new[] { item }).Any(one => one.Replicas is { Count: > 1 });
        _source = installation.Logs(project.Project.Id, project.Environment, item?.Service.Id);
        _ways = new(line => Set(_at with { Line = line }), filter => Set(_at with { Q = LogQuery.Narrowed(_at.Q, filter) }), () => Set(_at with { Q = "", Span = null }), OpenDeployment, () => LetGo());

        var known = new LogVocabulary(item == null ? _services.Select(one => one.Service.Name).ToArray() : Array.Empty<string>(), Fields, name => View is { } view ? LogQuery.ValuesOf(view.Records, name) : Array.Empty<string>());
        _search = new(known, q => Set(_at with { Q = q })) { Left = () => _log.Focus(FocusState.Programmatic) };
        _range = new(span => Set(_at with { Span = span, Line = null }));
        _more.Click += (_, _) => Items().ShowAt(_more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        _tools = new(_search, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _range, _more } });
        // A step of its own, so that Back undoes it.
        _histogram = new(span => Set(new(_at.Q, span), step: true)) { Opacity = 0, IsHitTestVisible = false };
        Canvas.SetZIndex(_histogram, 1);

        _log.Opens = line => Set(_at with { Line = line });
        _log.Older = () => _ = View?.Older();
        _log.Newer = () => _ = View?.Newer();
        _log.Newest = () => _ = View?.Newest();
        _log.Reading = away => View?.Reading(away);
        _log.Loaded += (_, _) => Take();
        _body.Children.Add(_log);
        _body.Children.Add(_instead);
        _all = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto }, new() { Height = new(1, GridUnitType.Star) } }, Children = { _tools, _histogram, _body } };
        Grid.SetRow(_histogram, 1);
        Grid.SetRow(_body, 2);
        Content = _all;

        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        _late.Tick += (_, _) => { _late.Stop(); Bones(); };
        _recount.Tick += (_, _) => _ = Count();
        Unloaded += (_, _) => Leave();
        if (item == null) _ = Learn();
    }

    private LogFeed? View => _feed is { Status: LogStatus.Loading } ? _seen ?? _feed : _feed;

    private bool Wide => ActualWidth >= PageRoom.Wide;

    /// <summary>It has something to show.</summary>
    public Task There => _there.Task;

    /// <summary>All of it is read once more.</summary>
    public Task Load()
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

    /// <summary>Nobody looks at it any more.</summary>
    public void Leave()
    {
        if (_left) return;
        _left = true;
        _feed?.Stop();
        _seen?.Stop();
        _late.Stop();
        _recount.Stop();
        _detail?.Close();
        _log.Close();
        _histogram.Close();
        _there.TrySetResult();
    }

    public void Dress()
    {
        _log.Dress();
        _histogram.Dress();
    }

    // MARK: Where someone is

    /// <summary>What the way to this page asks for, or the way back to how it was.</summary>
    public void Show(LogPlace at)
    {
        if (at == _at && _feed != null) return;
        var (was, first) = (_at, _feed == null);
        _at = at;
        _search.Value = at.Q;
        // An open line stays in sight: another search begins where it is.
        if (first || (was.Q, was.Span) != (at.Q, at.Span)) Read();
        _log.Open = at.Line;
        Detail();
    }

    /// <summary>Someone is somewhere else on this page.</summary>
    private void Set(LogPlace next, bool step = false)
    {
        if (_left || next == _at) return;
        // The way there comes back to it.
        if (step) { _route.Go(_route.Place.Ask(next)); return; }
        _route.Settle(_route.Place.Ask(next));
        Show(next);
    }

    private void OpenDeployment(Guid service, Guid deployment)
    {
        Set(_at with { Line = null });
        var place = _route.Place;
        _route.Go((place.Service == service ? place : place with { Service = service }).In(ServicePlace.Deployments) with { Deployment = deployment });
    }

    // MARK: What it shows

    private void Read()
    {
        if (_feed != _seen) _feed?.Stop();
        if (_there.Task.IsCompleted) _there = new();
        var feed = new LogFeed(_source, _at.Q, _at.Span, _at.Line);
        _feed = feed;
        feed.Changed += () => Show(feed);
        Show(feed);
        _ = feed.Run();
    }

    private void Show(LogFeed feed)
    {
        if (feed != _feed || _left) return;
        _search.Busy = feed.Status == LogStatus.Loading && _seen != null;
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
        _range.Show(view.Span, _at.Span != null);
        var any = view.Records.Count > 0;
        (_histogram.Opacity, _histogram.IsHitTestVisible) = (any ? 1 : 0, any);
        if (view.Status == LogStatus.Loading) { if (_instead.Children.Count == 0) _late.Start(); }
        else { _late.Stop(); Instead(view); _there.TrySetResult(); }
        _log.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any)
        {
            if (other) _log.Begin(view.Start);
            (_log.More, _log.Note) = ((view.HasOlder, view.HasNewer), view.Lost ? "Reconnecting" : null);
            _log.Look = Looks();
            _log.Say(view.Lines, view.Words);
            Take();
        }
        Detail();
        Recount(view, any);
    }

    /// <summary>The keys are the lines' as soon as there are any, unless someone types already.</summary>
    private void Take()
    {
        if (!_taken && _log.IsLoaded && FocusManager.GetFocusedElement(XamlRoot) is not TextBox) _taken = _log.Focus(FocusState.Programmatic);
    }

    private LogLook Looks()
    {
        var kept = Kept.Now.Lines ?? new();
        var columns = new List<LogColumn>();
        if (_item == null && kept.Service) columns.Add(new("service", Math.Min(20, Math.Max(4, _services.Select(one => one.Service.Name.Length).DefaultIfEmpty().Max()))));
        if (_replicas && (_item == null ? kept.Replica : kept.OwnReplica)) columns.Add(new("replica", 3));
        // All of a long message is one press away.
        return new() { Columns = columns, Wraps = kept.Wraps, Fields = kept.Fields, Most = 6, Dated = true, Stacks = !Wide, Inset = Wide ? 32 : 20 };
    }

    /// <summary>What is said where there are no lines to show.</summary>
    private void Instead(LogFeed view)
    {
        var says = view.Status == LogStatus.Failed ? (object)view.Failure : view.Records.Count == 0 ? (view.Q != "", _at.Span != null) : null;
        if (Equals(says, _says) && _instead.Children.FirstOrDefault() is not StackPanel) return;
        _says = says;
        _instead.Children.Clear();
        (string, Action) clear = ("Clear Search", () => Set(_at with { Q = "" }));
        var page = says switch
        {
            null => null,
            (string why, true) => new EmptyPage("This search cannot be read", why, clear),
            // Nobody answered: there is no more to say about it.
            (string why, false) when why == LogSource.Away => new EmptyPage(why, null, ("Try Again", () => _ = view.Retry())),
            (string why, false) => new EmptyPage("This could not be read", why, ("Try Again", () => _ = view.Retry())),
            (true, bool) => new EmptyPage("Nothing matches", null, clear),
            (false, true) => new EmptyPage("Nothing was written then", null, ("Show the Newest", () => Set(_at with { Span = null }))),
            _ => new EmptyPage("Nothing written yet"),
        };
        if (page != null) _instead.Children.Add(page);
    }

    /// <summary>Lines on their way.</summary>
    private void Bones()
    {
        if (_instead.Children.Count > 0 || View is not { Status: LogStatus.Loading }) return;
        var stacks = !Wide && Looks().Columns.Count > 0;
        var all = new StackPanel { Margin = new(20, 8, 20, 0) }.Named("Loading");
        for (var i = 0; i < 12; i++)
        {
            var wide = (Wide ? 520 : stacks ? 260 : 180) * new[] { 0.75, 1, 0.5, 0.9 }[i % 4];
            var line = new StackPanel { Orientation = stacks ? Orientation.Vertical : Orientation.Horizontal, Spacing = stacks ? 10 : 16, Height = stacks ? 48 : 24, Children = { Parts.Bone(stacks ? 96 : 56, height: 10), Parts.Bone(wide, height: 10) } };
            all.Children.Add(line);
        }
        _instead.Children.Add(all);
    }

    // MARK: The open line

    private void Detail()
    {
        if (_at.Line is not { } line)
        {
            if (_detail == null) return;
            _detail.Close();
            Place(null);
            return;
        }
        var beside = ActualWidth >= Roomy;
        if (_detail?.Beside != beside)
        {
            _detail?.Close();
            Place(new(_installation, _project, _item?.Service.Id, _replicas, _source, _ways, beside));
        }
        // One service without a search shows them right beside.
        _detail!.Show(line, Message(line), _item == null || _at.Q != "" || !beside, _at.Q != "" || _at.Span != null);
    }

    private void Place(LogDetail? next)
    {
        foreach (var room in new[] { _body, _all }) if (_detail != null) room.Children.Remove(_detail);
        _detail = next;
        if (next == null) return;
        Room();
        if (next.Beside) { Grid.SetColumn(next, 1); _body.Children.Add(next); }
        else { Grid.SetRowSpan(next, 3); Canvas.SetZIndex(next, 2); _all.Children.Add(next); }
        _ = Motion.To(next, "Opacity", 1, "surface", from: 0);
    }

    /// <summary>How much of the page the open line takes.</summary>
    private void Room()
    {
        if (_detail is not { } detail) return;
        (detail.Width, detail.Margin) = detail.Beside ? (Math.Clamp(ActualWidth * 0.34, 380, 560), new Thickness(0, 0, 16, 16)) : (double.NaN, default(Thickness));
        detail.Under = detail.Beside ? 0 : BarRoom.Depth(ActualWidth) + 8;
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
        if (_left || View is not { Records.Count: > 0 } view) return;
        var turn = ++_count;
        try
        {
            var bars = await _source.Bars(view.Q, view.Span, Wide ? 120 : 60);
            if (turn != _count || _left) return;
            _histogram.Bars = bars;
        }
        // The one before stays until the next time.
        catch (LogUnread) { if (turn != _count || _left) return; }
        if (view.Span.Until != null) return;
        var now = DateTimeOffset.Now;
        _recount.Interval = TimeSpan.FromSeconds(now - view.Span.Start(now) <= TimeSpan.FromHours(6) + TimeSpan.FromMinutes(1) ? 10 : 60);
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
        if (_item != null) menu.Items.Add(Parts.Item("Show All Services", () => _route.Go((_route.Place.LeaveService() with { ProjectPlace = ProjectPlace.Logs }).Ask(_at))));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Parts.Check("Wrap Lines", kept.Wraps, () => Keep(kept with { Wraps = !kept.Wraps })));
        if (_item == null) menu.Items.Add(Parts.Check("Service", kept.Service, () => Keep(kept with { Service = !kept.Service })));
        if (_replicas) menu.Items.Add(_item == null ? Parts.Check("Replica", kept.Replica, () => Keep(kept with { Replica = !kept.Replica })) : Parts.Check("Replica", kept.OwnReplica, () => Keep(kept with { OwnReplica = !kept.OwnReplica })));
        menu.Items.Add(Parts.Check("Fields", kept.Fields, () => Keep(kept with { Fields = !kept.Fields })));
        return menu;

        void Keep(KeptLines next)
        {
            Kept.Keep(all => all with { Lines = next });
            _log.Look = Looks();
        }
    }

    private async Task Download()
    {
        if (View is not { Records.Count: > 0 } view) return;
        var environment = _project.Project.Environments?.FirstOrDefault(one => one.Id == _project.Environment);
        var name = _item?.Service.Name ?? $"{_project.Project.Name.ToLowerInvariant().Replace(' ', '-')}{(environment == null ? "" : $"-{environment.Name.ToLowerInvariant().Replace(' ', '-')}")}";
        if (await new LogDownload(this, name, _source, view, _histogram.Bars.Count == 0 ? null : _histogram.Bars.Sum(one => one.Total)).Show() is { } said) Say(said);
    }

    /// <summary>Something is done: it says so for a moment, at its foot.</summary>
    private async void Say(string words)
    {
        var text = Text.Say(words, "caption", weight: FontWeights.Medium, on: Ground.Over).Digits();
        text.Margin = new(16, 0, 16, 0);
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        var note = Parts.Raised(text, "menu");
        (note.Height, note.CornerRadius, note.HorizontalAlignment, note.VerticalAlignment, note.Margin, note.IsHitTestVisible) = (36, new(18), HorizontalAlignment.Center, VerticalAlignment.Bottom, new(0, 0, 0, 24), false);
        Grid.SetRow(note, 2);
        Canvas.SetZIndex(note, 3);
        _all.Children.Add(note);
        FrameworkElementAutomationPeer.CreatePeerForElement(text)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        await Motion.To(note, "Opacity", 1, "surface", from: 0);
        await Task.Delay(2200);
        await Motion.To(note, "Opacity", 0, "surface");
        _all.Children.Remove(note);
    }

    // MARK: What there is room for

    private void Fit(double width)
    {
        var wide = width >= PageRoom.Wide;
        (_tools.Wide, _tools.Margin) = (wide, new(20, BarRoom.Depth(width) + (wide ? 0 : 10), 20, 0));
        _histogram.Margin = new(20, wide ? 20 : 14, 20, wide ? 16 : 4);
        _log.Look = Looks();
        Room();
        Detail();
        if (View is { } view) Recount(view, view.Records.Count > 0);
    }

    // MARK: The keys

    public void Search()
    {
        // Over the lines nobody sees it.
        if (_detail is { Beside: false }) Set(_at with { Line = null });
        _search.Take();
    }

    /// <summary>What is marked, or begun, is let go before the page is left, and then the open line is closed.</summary>
    /// <returns>Whether there was any of it.</returns>
    public bool LetGo()
    {
        if (_histogram.Cancel() || _log.Unmark()) return true;
        if (_at.Line == null) return false;
        Set(_at with { Line = null });
        _log.Focus(FocusState.Programmatic);
        return true;
    }

    /// <summary>The search and what stands at its side, or under it where both have no room.</summary>
    private sealed partial class LogTools : Panel
    {
        /// <summary>The least the search can be read in.</summary>
        private const double Least = 144, Gap = 8, Tall = 60;
        private readonly FrameworkElement _search, _trail;

        public LogTools(FrameworkElement search, FrameworkElement trail)
        {
            (_search, _trail) = (search, trail);
            Children.Add(search);
            Children.Add(trail);
        }

        public bool Wide { get; set { if (field != value) { field = value; InvalidateMeasure(); } } }

        private bool Shares(double width) => width - _trail.DesiredSize.Width - Gap >= Least;

        protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
        {
            _trail.Measure(new(double.PositiveInfinity, available.Height));
            var shares = Shares(available.Width);
            _search.Measure(new(shares ? available.Width - _trail.DesiredSize.Width - Gap : available.Width, available.Height));
            var (a, b) = (_search.DesiredSize.Height, _trail.DesiredSize.Height);
            return new(available.Width, shares ? Math.Max(Wide ? Tall : 0, Math.Max(a, b)) : a + Gap + b);
        }

        protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size size)
        {
            var (trail, search, shares) = (_trail.DesiredSize, _search.DesiredSize.Height, Shares(size.Width));
            var width = Math.Min(shares ? size.Width - trail.Width - Gap : size.Width, _search.MaxWidth);
            _search.Arrange(new(0, shares ? (size.Height - search) / 2 : 0, width, search));
            _trail.Arrange(new(shares ? size.Width - trail.Width : 0, shares ? (size.Height - trail.Height) / 2 : search + Gap, trail.Width, trail.Height));
            return size;
        }
    }
}
