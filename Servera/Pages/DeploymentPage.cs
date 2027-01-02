using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Log;
using Servera.Core.Model;
using Servera.Frame;
using Servera.Log;
using Servera.Look;
using Windows.System;

namespace Servera.Pages;

/// <summary>One deployment, a step closer: how it is, how it got there, and its log.</summary>
internal sealed partial class DeploymentPage : UserControl
{
    /// <summary>How wide its sentences run, and the least its log keeps.</summary>
    private const double Sentence = 680, Least = 240;
    private readonly OpenService _open;
    private readonly Route _route;
    private readonly DeploymentStream _stream;
    private readonly CancellationTokenSource _stop = new();
    private readonly DispatcherTimer _time = new();
    private readonly TaskCompletionSource _there = new();
    private Task? _follows;
    private Dictionary<Guid, string> _people = [];
    private IReadOnlyList<Deployment> _known = Array.Empty<Deployment>();

    // What was deployed.
    private readonly Button _back = Parts.Round(Icons.ChevronLeft, "Back", size: 22), _more = Parts.Round(Icons.Ellipsis, "More", filled: true), _visit = Parts.Pill("Open", away: true);
    private readonly TextBlock _title = Text.Say("", "subtitle", weight: FontWeights.SemiBold), _facts = Text.Say("", "caption", "fg-muted").Digits();
    private readonly Grid _bar;
    // How it is.
    private readonly StateRing _ring = new();
    private readonly StateHead _state;
    private readonly StackPanel _why = new() { Margin = new(40, 0, 0, 0) };
    private readonly StackPanel _head;
    // Over the log: its steps, and the field that searches it.
    private readonly FlowRow _steps = new() { Margin = new(-10, 0, 0, 0) };
    private readonly TextBox _word = Parts.Field("Search log");
    private readonly StackPanel _search;
    private readonly Grid _tools;
    private readonly LogView _log = new();
    /// <summary>What is said where there are no lines to show.</summary>
    private FrameworkElement? _instead;
    private readonly Grid _under = new();
    private readonly StackPanel _over;
    private readonly ScrollViewer _way;

    private (Deployment Deployment, bool Wide, string? Person, int Known)? _shown;
    /// <summary>The steps on display, and the first line that was kept then.</summary>
    private (IReadOnlyList<DeployStep> All, long? Kept) _stepped = (Array.Empty<DeployStep>(), null);
    private bool _wide = true;

    public DeploymentPage(OpenService open, Route route, Guid deployment)
    {
        (_open, _route) = (open, route);
        _stream = open.Installation.Deployment(deployment);
        _state = new(_ring, StateRing.Size, 12);

        AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level1);
        _title.TextWrapping = TextWrapping.Wrap;
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _title, _facts } };
        _back.Click += (_, _) => _route.Farther();
        (_back.Margin, _visit.Margin) = (new(0, 0, 6, 0), new(12, 0, 0, 0));
        _visit.Click += async (_, _) => { if (_open.Item.Primary is { } address) await Launcher.LaunchUriAsync(address.Url); };
        _more.Margin = new(8, 0, 0, 0);
        _more.Click += (_, _) => Items().ShowAt(_more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        _bar = InLine(_back, words, _visit, _more);

        _head = new() { MaxWidth = 880 + 60, HorizontalAlignment = HorizontalAlignment.Left, Children = { _state, _why } };

        var close = Parts.Round(Icons.X, "Close Search");
        close.Click += (_, _) => Search(false);
        _search = new() { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed, Children = { _word, close } };
        _word.Width = 288;
        _word.TextChanged += (_, _) => Lines();
        _word.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape) { e.Handled = true; Search(false); } };
        _steps.Named("Steps");
        _tools = new() { ColumnSpacing = 16, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Children = { _steps, _search } };
        Grid.SetColumn(_search, 1);

        _over = new() { Children = { _bar, _head, _tools } };
        _under.Children.Add(_log);
        _way = new() { Content = new StackPanel { Children = { _over, _under } }, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };

        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        _way.SizeChanged += (_, _) => Share();
        _over.SizeChanged += (_, _) => Share();
        _stream.Changed += Show;
        _time.Tick += (_, _) => Tick();
        Loaded += (_, _) => Tick();
        Unloaded += (_, _) => Leave();
    }

    public Guid Id => _stream.Id;

    /// <summary>What there is to know of it for now. Asked for once more, it says what happened to it since.</summary>
    public Task Load()
    {
        if (_follows is { IsCompleted: false } || _stream.Ended && !_stream.Failed) return _stream.Deployment == null ? _there.Task : _stream.Refresh(_stop.Token);
        _follows = _stream.Follow(_stop.Token);
        return _there.Task;
    }

    /// <summary>Nobody looks at it any more.</summary>
    public void Leave()
    {
        _stop.Cancel();
        _time.Stop();
        _log.Close();
    }

    // MARK: What there is room for

    /// <summary>Things side by side want room, and the bar has the way back where it has none for all of its names.</summary>
    private void Fit(double width)
    {
        _wide = width >= PageRoom.Wide;
        var (tight, right) = (width < BarRoom.Roomy, _wide ? 24 : 20);
        _back.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
        _bar.Margin = new(!_wide ? 20 : tight ? 60 : 14, BarRoom.Depth(width) + (_wide ? 20 : 12), right, _wide ? 8 : 12);
        _title.MaxLines = _wide ? 1 : 2;
        _head.Margin = new(_wide ? 20 : 16, _wide ? 12 : 4, right, 14);
        _tools.Margin = new(_wide ? 60 : 20, 0, right, 8);
        _log.Look = _log.Look with { Inset = _wide ? 60 : 20, Stacks = !_wide };
        Tools();
        Show();
    }

    /// <summary>The log has what is left of the page. Where that is too little it keeps half of it, and the page scrolls.</summary>
    private void Share()
    {
        var left = _way.ActualHeight - _over.ActualHeight;
        _under.Height = left >= Least ? left : Math.Max(Least, _way.ActualHeight / 2);
    }

    // MARK: What it shows

    private void Show()
    {
        if (_stream.Deployment is not { } one)
        {
            if (_stream.Missing) Content = new EmptyPage("This deployment is not here", "It may have been deleted.", ("All Deployments", _route.Farther));
            else if (_stream.Failed) Content = new EmptyPage("This deployment could not be read", "Servera did not answer.", ("Try Again", () => _ = Load()));
            if (_stream.Missing || _stream.Failed) _there.TrySetResult();
            return;
        }
        if (Content != _way) Content = _way;
        var person = one.TriggeredBy is { } id ? _people.GetValueOrDefault(id) : null;
        if (_shown != (one, _wide, person, _known.Count))
        {
            var first = _shown == null;
            _shown = (one, _wide, person, _known.Count);
            if (first) _ = Known(one);
            var title = one.Title(person, _known);
            _title.Text = title;
            ToolTipService.SetToolTip(_title, one.Pulled ?? title);
            _visit.Visibility = one.Status == "active" && _open.Item.Primary != null ? Visibility.Visible : Visibility.Collapsed;
            Why(one);
        }
        var steps = _stream.Steps;
        var (word, problem) = (one.Word(_open.Item), DeployProblem.Of(one));
        _ring.Show(problem?.Tone ?? word.Tone, word.Busy, DeployStep.Reach(one, steps));
        // A step leads to its line for as long as that is kept.
        var kept = _stream.Lines.Count == 0 ? (long?)null : _stream.Lines[0].Seq;
        if (!steps.SequenceEqual(_stepped.All) || steps.Any(one => Leads(one, kept) != Leads(one, _stepped.Kept))) Steps(steps, kept);
        Lines();
        Tick();
        if (_stream.Ended || _stream.Failed || _stream.Lines.Count > 0) _there.TrySetResult();
    }

    /// <summary>Whose names it needs, and the title of the one it puts back.</summary>
    private async Task Known(Deployment one)
    {
        if (one.Source?.PutBack == null && !_open.IsElse(one.TriggeredBy)) return;
        if (_open.Project.Project.WorkspaceId is { } workspace && _open.IsElse(one.TriggeredBy)) _people = await _open.Installation.People(workspace);
        if (one.Source?.PutBack != null) _known = await _open.Ask("deployments?limit=100", Answers.Default.IReadOnlyListDeployment) ?? _known;
        Show();
    }

    private void Tick()
    {
        if (_stream.Deployment is not { } one) return;
        var (now, word, problem) = (DateTimeOffset.Now, one.Word(_open.Item), DeployProblem.Of(one));
        _state.Title = problem?.Title ?? word.Label;
        _state.Say(word.Busy ? Format.Stopwatch(now - one.RunningSince) : problem == null || one.Status == "crashed" ? one.Aside(now) : null);
        Facts(one, now);
        _time.Interval = TimeSpan.FromSeconds(word.Busy ? 1 : 30);
        if (IsLoaded) _time.Start();
    }

    /// <summary>Who deployed it, from where, and when: once it is over. While it runs its clock says when, and its title what.</summary>
    private void Facts(Deployment one, DateTimeOffset now)
    {
        _facts.Visibility = one.InProgress ? Visibility.Collapsed : Visibility.Visible;
        var ago = Format.Ago(one.CreatedAt, now);
        // A link that has the keys is not taken away for the same words.
        if (one.InProgress || (string?)_facts.Tag == ago && Equals(_facts.DataContext, _shown)) return;
        (_facts.Tag, _facts.DataContext) = (ago, _shown);
        _facts.Inlines.Clear();
        ToolTipService.SetToolTip(_facts, Format.DateTime(one.CreatedAt));
        foreach (var part in new[] { one.ByWhom(_shown?.Person), _wide ? one.Branch : null }) { if (part != null) Add(new Run { Text = part }); }
        if (one.Commit is { } commit)
        {
            var sha = new Run { Text = DeploymentWords.Short(commit), FontFamily = Text.Code };
            if (one.CommitUrl is { } url)
            {
                var link = new Hyperlink { NavigateUri = url, UnderlineStyle = UnderlineStyle.None, Foreground = Inks.Of("fg-muted"), Inlines = { sha } }.Named($"Commit {sha.Text}");
                ToolTipService.SetToolTip(link, one.CommitHint);
                Add(link);
            }
            else Add(sha);
        }
        Add(new Run { Text = ago });

        void Add(Inline part)
        {
            if (_facts.Inlines.Count > 0) _facts.Inlines.Add(new Run { Text = " · " });
            _facts.Inlines.Add(part);
        }
    }

    /// <summary>What it waits for, or what went wrong with it and where that is mended.</summary>
    private void Why(Deployment one)
    {
        _why.Children.Clear();
        if (one.WaitsFor is { } waits) Say(waits, "lead", "fg-muted", 4).Digits();
        if (DeployProblem.Of(one) is not { } problem) return;
        if (problem.Detail is { } detail) Say(detail + (DeployProblem.LeftTheOneBefore(one, _open.Item) ? " Visitors still have the version before." : ""), "lead", "fg", 4);
        if (problem.Line is { } line) Say(line, "caption", "fg", 8).FontFamily = Text.Code;
        var ways = new FlowRow(8, 8) { Margin = new(0, 14, 0, 0) };
        if (problem.Fix is { } fix && Way(one, fix) is { } way)
        {
            var button = Parts.Pill(fix.Label, main: true, away: fix.Kind == FixKind.Checks);
            button.Click += (_, _) => way();
            ways.Children.Add(button);
        }
        // What a running one printed is in the service's log, not in its deployment's.
        if (one.Status == "crashed")
        {
            var logs = Parts.Pill("View Logs");
            logs.Click += (_, _) => _route.Go(_route.Place.In(ServicePlace.Logs));
            ways.Children.Add(logs);
        }
        if (ways.Children.Count > 0) _why.Children.Add(ways);

        TextBlock Say(string text, string step, string ink, double above)
        {
            var says = Text.Say(text, step, ink);
            (says.TextWrapping, says.IsTextSelectionEnabled, says.MaxWidth, says.HorizontalAlignment, says.Margin, says.LineHeight) = (TextWrapping.Wrap, true, Sentence, HorizontalAlignment.Left, new(0, above, 0, 0), Math.Round(says.FontSize * 1.22) + 3);
            _why.Children.Add(says);
            return says;
        }
    }

    private Action? Way(Deployment one, Fix fix) => fix.Kind switch
    {
        FixKind.Place => () => _route.Go(_route.Place.In(fix.Place)),
        FixKind.Servers => () => _route.Home(HomePlace.Servers),
        FixKind.Sources or FixKind.Updates => () => _route.Home(HomePlace.Settings),
        FixKind.Checks when one.ChecksUrl is { } url => async () => await Launcher.LaunchUriAsync(url),
        _ => null,
    };

    // MARK: Its steps

    private static bool Leads(DeployStep step, long? kept) => step.Seq >= kept;

    /// <summary>The steps and how long each took. A press brings the step's first line to the top.</summary>
    /// <param name="kept">The first line that is kept.</param>
    private void Steps(IReadOnlyList<DeployStep> steps, long? kept)
    {
        _stepped = (steps, kept);
        _steps.Children.Clear();
        // The times come all at once when it is over: one after the other they would push the steps to come aside.
        var over = steps.All(one => one.State is not (StepState.Now or StepState.Later));
        foreach (var step in steps)
        {
            var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, MinHeight = 32, Padding = new(10, 0, 10, 0), Children = { Text.Say(step.Label, "body", Ink(step.State), FontWeights.Medium) } };
            var took = over && step.Took is { TotalSeconds: >= 0.1 } time ? Format.Duration(time) : null;
            if (took != null) words.Children.Add(Text.Say(took, "body", "fg-muted").Digits());
            // Of a very long log the first lines are not kept.
            if (!Leads(step, kept)) { _steps.Children.Add(words); continue; }
            var button = Parts.Quiet(words, took == null ? step.Label : $"{step.Label}, {took}");
            (button.MinHeight, button.CornerRadius) = (32, new(16));
            button.Click += (_, _) => { _word.Text = ""; Lines(); _log.Go(step.Seq!.Value); };
            _steps.Children.Add(button);
        }

        static string Ink(StepState state) => state switch { StepState.Done => "fg", StepState.Now or StepState.Held => "warning", StepState.Later => "fg-subtle", StepState.Failed => "danger", _ => "fg-muted" };
    }

    // MARK: Its log

    private void Lines()
    {
        var word = _word.Text.Trim();
        var lines = LogLine.With(word, _stream.Shown);
        if (_instead != null) _under.Children.Remove(_instead);
        _instead = _stream.Failed && _stream.Lines.Count == 0 ? Unread()
            : lines.Count == 0 && word != "" ? Beside(Text.Say($"No lines match “{word}”.", "body", "fg-muted")) : null;
        if (_instead != null) _under.Children.Add(_instead);
        _log.Visibility = _instead == null ? Visibility.Visible : Visibility.Collapsed;
        if (_instead == null) _log.Say(lines, word == "" ? Array.Empty<string>() : new[] { word });

        FrameworkElement Unread()
        {
            var again = Parts.Pill("Try Again");
            again.Click += (_, _) => _ = Load();
            return Beside(Text.Say("The log could not be read", "body", "fg-muted"), again);
        }

        StackPanel Beside(params UIElement[] all)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new(_wide ? 60 : 20, 12, 20, 0), VerticalAlignment = VerticalAlignment.Top };
            foreach (var one in all) row.Children.Add(one);
            return row;
        }
    }

    /// <summary>Opens the search over its lines, or closes it.</summary>
    public void Search(bool on = true)
    {
        if (on && _stream.Lines.Count == 0) return;
        _search.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Tools();
        if (on) { _word.Focus(FocusState.Programmatic); _word.SelectAll(); return; }
        _word.Text = "";
        Lines();
        // Only what is there can have the keys.
        _log.UpdateLayout();
        _log.Focus(FocusState.Programmatic);
    }

    /// <summary>In a small window the field takes the place of the steps.</summary>
    private void Tools() => _steps.Visibility = _wide || _search.Visibility == Visibility.Collapsed ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What was marked in the log is let go before the page is left, and then the search is closed.</summary>
    /// <returns>Whether there was any of it.</returns>
    public bool LetGo()
    {
        if (_log.Unmark()) return true;
        if (_search.Visibility == Visibility.Collapsed) return false;
        Search(false);
        return true;
    }

    public void Dress() => _log.Dress();

    private MenuFlyout Items()
    {
        var menu = _stream.Deployment is { } one ? DeploymentList.Items(one) : Parts.Menu();
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Parts.Item("Search Log", () => Search(), "Ctrl+F"));
        menu.Items.Add(Parts.Item("Download Log", () => _ = Download()));
        foreach (var item in menu.Items.TakeLast(2)) item.IsEnabled = _stream.Lines.Count > 0;
        return menu;
    }

    /// <summary>Its log as a file, as the server has it.</summary>
    private async Task Download()
    {
        if (_stream.Deployment is not { } one) return;
        var service = _open.Item.Service;
        await Files.Save(this, $"{service.Slug ?? service.Name}-{(one.Commit is { } commit ? DeploymentWords.Short(commit) : $"{one.Id}"[..8])}", "Text", ".txt", "The log could not be saved", path =>
        {
            // More may come while it is written.
            var lines = _stream.Lines.ToArray();
            return File.WriteAllLinesAsync(path, lines.Select(line => $"{line.Ts.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ} {line.Line}"));
        });
    }

    /// <summary>Beside each other, and the second has the room.</summary>
    private static Grid InLine(params FrameworkElement[] parts)
    {
        var line = new Grid();
        foreach (var part in parts)
        {
            Grid.SetColumn(part, line.ColumnDefinitions.Count);
            line.ColumnDefinitions.Add(new() { Width = line.ColumnDefinitions.Count == 1 ? new(1, GridUnitType.Star) : GridLength.Auto });
            line.Children.Add(part);
        }
        return line;
    }
}
