using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Model;
using Servera.Look;

namespace Servera.Pages;

/// <summary>Every deployment of a service, the newest first: what was deployed, and when.</summary>
internal sealed partial class DeploymentsPage : UserControl
{
    private readonly DeploymentList _list;
    private readonly DispatcherTimer _time = new();

    public DeploymentsPage(OpenService open, Route route)
    {
        Service = open.Item.Service.Id;
        _list = new(open, route);
        Content = new PageColumn(new StackPanel { Children = { _list } });
        SizeChanged += (_, e) => _list.Wide = e.NewSize.Width >= PageRoom.Wide;
        _time.Tick += (_, _) => Tick();
        Loaded += (_, _) => Tick();
        Unloaded += (_, _) => _time.Stop();
    }

    public Guid Service { get; }

    public async Task Load()
    {
        await _list.Load();
        if (IsLoaded) Tick();
    }

    /// <summary>The keys go on from this one.</summary>
    public void Take(Guid deployment) => _list.Take(deployment);

    private void Tick()
    {
        _list.Tick(DateTimeOffset.Now);
        _time.Interval = TimeSpan.FromSeconds(_list.Going ? 1 : 30);
        _time.Start();
    }
}

internal sealed partial class DeploymentList(OpenService open, Route route) : ServicePart
{
    /// <summary>How many are asked for at first, and how many more come with each press.</summary>
    private const int First = 30, More = 100;
    private readonly List<(TextBlock Says, Action<DateTimeOffset> Tell)> _times = [];
    private readonly Dictionary<Guid, Button> _rows = [];
    private IReadOnlyList<Deployment>? _all;
    private Dictionary<Guid, string> _people = [];
    private bool _asked, _older = true, _olderFailed, _asks;

    public override bool Going => _all?.Any(one => one.InProgress) == true;

    public override async Task Load()
    {
        var newest = await open.Ask($"deployments?limit={First}", Answers.Default.IReadOnlyListDeployment);
        _asked = true;
        // What the newest push out of their page still has its place while older ones stand under it.
        if (newest != null) Keep(newest.Concat((_all ?? []).Where(one => one.CreatedAt < newest.Select(other => other.CreatedAt).DefaultIfEmpty().Min())));
        await Known();
        Lay();
    }

    private async Task Older()
    {
        if (_asks || _all is not [.., var last]) return;
        _asks = true;
        var more = await open.Ask($"deployments?limit={More}&before={last.Id}", Answers.Default.IReadOnlyListDeployment);
        (_asks, _olderFailed) = (false, more == null);
        if (more != null)
        {
            var known = _all.Count;
            Keep(_all.Concat(more));
            // An installation that knows no "before" gives the newest again.
            _older = more.Count == More && _all.Count > known;
        }
        await Known();
        Lay();
    }

    private void Keep(IEnumerable<Deployment> all) => _all = all.DistinctBy(one => one.Id).ToArray();

    /// <summary>Names are only asked for where somebody else deployed.</summary>
    private async Task Known()
    {
        if (open.Project.Project.WorkspaceId is { } workspace && _all?.Any(one => open.IsElse(one.TriggeredBy)) == true) _people = await open.Installation.People(workspace);
    }

    public void Take(Guid deployment) { if (_rows.TryGetValue(deployment, out var row)) row.Focus(FocusState.Programmatic); }

    public override void Tick(DateTimeOffset now) { foreach (var (_, tell) in _times) tell(now); }

    protected override void Lay()
    {
        _times.Clear();
        _rows.Clear();
        var pane = new Pane();
        Fill(pane);
        Show(pane);
        Tick(DateTimeOffset.Now);
        Visibility = pane.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fill(Pane pane)
    {
        if (_all == null)
        {
            // On its way: that they could not be read is known later.
            if (!_asked) return;
            pane.Add(new Row("The deployments could not be read"));
            pane.Add(Row.More("Try Again", () => _ = Load()));
            return;
        }
        if (_all.Count == 0)
        {
            var source = !string.IsNullOrEmpty(open.Item.Config?.Source?.Type);
            pane.Add(new Row(source ? "Not deployed yet" : "Nothing to deploy yet"));
            if (!source) pane.Add(Row.More("Choose Source", () => route.Go(route.Place.In(ServicePlace.Settings))));
            return;
        }
        var (alike, broken) = (DeploymentWords.Alike(_all), DeployProblem.Unmended(_all, open.Item)?.Id);
        foreach (var one in _all) pane.Add(Of(one, alike.Contains(one.Id), one.Id == broken));
        if (_olderFailed)
        {
            pane.Add(new Row("Older deployments could not be read"));
            pane.Add(Row.More("Try Again", () => _ = Older()));
        }
        else if (_older && _all.Count >= First) pane.Add(Row.More("Show Older", () => _ = Older(), dots: true));
    }

    /// <summary>
    /// One deployment in one line: a dot where it is not simply past, what was deployed, and when. A second line says why it
    /// failed, or who, where another row reads the same.
    /// </summary>
    /// <param name="broken">It failed or was held back, and nothing has mended that yet.</param>
    private Grid Of(Deployment one, bool alike, bool broken)
    {
        var (problem, person) = (DeployProblem.Of(one), one.TriggeredBy is { } id ? _people.GetValueOrDefault(id) : null);
        var title = one.Title(person, _all);
        // The place of the dot stays where there is none, so that the titles stand in one line.
        var dot = one.Status == "active" ? Parts.Dot(Tone.Success) : one.InProgress ? Parts.Dot(Tone.Warning, busy: true) : broken && problem != null ? Parts.Dot(problem.Tone) : Row.NoDot();
        var says = Text.Say(title, "body", weight: FontWeights.Medium, on: Ground.Pane);
        if (!Wide) (says.TextWrapping, says.MaxLines) = (TextWrapping.Wrap, 2);
        var when = Text.Say("", Wide ? "body" : "caption", "fg-muted", on: Ground.Pane).Digits();
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { says } };
        if (!Wide) words.Children.Add(when);
        // Why it failed, what it waits for, or else who made it.
        var reason = DeployProblem.Reason(one);
        var note = reason ?? one.WaitsFor ?? (alike ? one.Who(person) : null);
        if (note != null)
        {
            var under = Text.Say(note, "caption", reason != null && broken ? Inks.Words(problem!.Tone) : "fg-muted", on: Ground.Pane).Digits();
            under.TextWrapping = TextWrapping.Wrap;
            words.Children.Add(under);
        }
        var line = new Grid { MinHeight = Row.Tall, Padding = new(20, 10, 68, 10), ColumnSpacing = 16, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Children = { dot, words } };
        Grid.SetColumn(words, 1);
        if (Wide) { Grid.SetColumn(when, 2); line.Children.Add(when); }

        var button = new Button { Style = (Style)Application.Current.Resources["Row"], Background = Inks.Of("surface-2", Ground.Pane), Content = line };
        button.Click += (_, _) => route.OpenDeployment(one.Id);
        ToolTipService.SetToolTip(button, Format.DateTime(one.CreatedAt));
        _rows[one.Id] = button;
        _times.Add((when, Tell));

        var more = Parts.Quiet(new Grid { Width = 32, Height = 32, Children = { Icons.Drawn(Icons.Ellipsis, 18, Inks.Of("fg-muted", Ground.Pane)) } }, $"More for {title}");
        (more.HorizontalAlignment, more.VerticalAlignment, more.MinHeight, more.Margin, more.Background) = (HorizontalAlignment.Right, VerticalAlignment.Center, 32, new(0, 0, 14, 0), Inks.Of("surface-3", Ground.Pane));
        var row = new Grid { Children = { button } };
        if (Items(one) is { Items.Count: > 0 } items)
        {
            more.Flyout = items;
            row.ContextFlyout = Items(one);
            row.Children.Add(more);
        }
        return row;

        // "Live · 48 min ago", "Building · 0:42": when, after its word where the word says something.
        void Tell(DateTimeOffset now)
        {
            var word = one.Word(open.Item);
            when.Inlines.Clear();
            if (word.Busy) Say($"{word.Label} · {Format.Stopwatch(now - one.RunningSince)}", "warning");
            else
            {
                var named = problem == null && (one.Status is "active" or "cancelled" or "skipped" || one.IsStopped(open.Item));
                if (named) Say(word.Label, one.Status == "active" ? "fg" : "fg-muted");
                Say((named ? " · " : "") + Format.Ago(one.CreatedAt, now), "fg-muted");
            }
            AutomationProperties.SetName(button, string.Join(", ", new[] { title, note, string.Concat(when.Inlines.OfType<Run>().Select(run => run.Text)) }.Where(part => part != null)));

            void Say(string text, string ink) => when.Inlines.Add(new Run { Text = text, Foreground = Inks.Of(ink, Ground.Pane) });
        }
    }

    /// <summary>What can be done with it from everywhere.</summary>
    public static MenuFlyout Items(Deployment one)
    {
        var menu = Parts.Menu();
        if (one.Commit is { } commit) menu.Items.Add(Parts.Item("Copy Commit", () => Parts.Take(commit)));
        else if (one.Pulled is { } image) menu.Items.Add(Parts.Item("Copy Image", () => Parts.Take(image)));
        return menu;
    }
}
