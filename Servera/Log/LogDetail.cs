using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Shapes;
using Servera.Core;
using Servera.Core.Log;
using Servera.Core.Model;
using Servera.Look;

namespace Servera.Log;

/// <summary>What the page does for the open line.</summary>
/// <param name="Open">Another line instead.</param>
/// <param name="Narrow">The search with one more condition.</param>
/// <param name="All">Every line of that time, without a search.</param>
/// <param name="Deployment">Of a service.</param>
internal sealed record LogWays(Action<long> Open, Action<string> Narrow, Action All, Action<Guid, Guid> Deployment, Action Close);

/// <summary>
/// One message: what it says, its fields, where it was written, and what came around it. It stands beside the list on a pane of
/// its own, or over it where both have no room.
/// </summary>
internal sealed partial class LogDetail : UserControl
{
    /// <summary>How many of its service's messages are shown before and after it, and the lines read to find them.</summary>
    private const int Each = 5, Reads = 50;
    private readonly Installation _installation;
    private readonly OpenProject _project;
    private readonly Guid? _service;
    private readonly bool _replicas;
    private readonly LogSource _source;
    private readonly LogWays _ways;
    private readonly Ground _on;
    private readonly Grid _all;
    private readonly Action _began;
    private readonly Grid _head = new() { Height = 56 };
    private readonly StackPanel _line = new() { Spacing = 20 }, _around = new() { Spacing = 4, Margin = new(0, 28, 0, 0) };
    private readonly CancellationTokenSource _stop = new();

    private long _id;
    private int _turn;
    /// <summary>The message as far as the list has it, and the lines around it as they were read.</summary>
    private IReadOnlyList<LogRecord> _listed = Array.Empty<LogRecord>(), _near = Array.Empty<LogRecord>();
    private IReadOnlyList<LogLine> _read = Array.Empty<LogLine>();
    private bool _shows, _searched, _gone;
    private string? _failure;
    private IReadOnlyList<Deployment> _deployments = Array.Empty<Deployment>();
    private Guid? _asked;
    /// <summary>What is on display by now.</summary>
    private object? _said, _saidAround;

    /// <param name="service">Whose lines these are, where it is one service's.</param>
    /// <param name="replicas">Something here runs more than once.</param>
    /// <param name="beside">It stands beside the list, not over it.</param>
    public LogDetail(Installation installation, OpenProject project, Guid? service, bool replicas, LogSource source, LogWays ways, bool beside)
    {
        (_installation, _project, _service, _replicas, _source, _ways, Beside, _on) = (installation, project, service, replicas, source, ways, beside, beside ? Ground.Pane : Ground.Page);
        var way = new ScrollViewer { Content = new Grid { Children = { new StackPanel { Margin = new(20, 0, 20, 32), Children = { _line, _around } } } }, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };
        _all = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new(1, GridUnitType.Star) } }, Children = { _head, way } };
        Grid.SetRow(way, 1);
        (_all.Background, _all.CornerRadius) = beside ? (Inks.Of("pane"), new CornerRadius(DesignTokens.Corner("card"))) : (Inks.Of("bg"), default(CornerRadius));
        Content = _all;
        _began = () => way.ChangeView(null, 0, null, disableAnimation: true);
        this.Named("Line");
    }

    /// <summary>Nobody looks at it any more.</summary>
    public void Close()
    {
        _turn++;
        _stop.Cancel();
    }

    public bool Beside { get; }

    /// <summary>What lies over it: the bar, where it has the whole page.</summary>
    public double Under { set => _all.Padding = new(0, value, 0, 0); }

    /// <param name="listed">The message the line is part of, as far as the list has it.</param>
    /// <param name="around">The lines around it are shown: the list beside it does not.</param>
    /// <param name="all">There is a search to leave.</param>
    public void Show(long id, IReadOnlyList<LogRecord> listed, bool around, bool all)
    {
        var other = id != _id;
        var asks = other || around && !_shows;
        (_id, _listed, _shows, _searched) = (id, listed, around, all);
        if (other)
        {
            (_gone, _failure) = (false, null);
            // Its neighbours are often known: the one before was one of them.
            if (_near.All(one => one.Id != id)) (_near, _read) = (Array.Empty<LogRecord>(), Array.Empty<LogLine>());
            _began();
        }
        Say();
        if (asks) _ = Look();
    }

    /// <summary>What came around it. Of the newest line more is still to come.</summary>
    private async Task Look()
    {
        var turn = ++_turn;
        try
        {
            while (_shows || _listed.Count == 0)
            {
                var page = await _source.Around(_id, Reads, _stop.Token);
                if (turn != _turn) return;
                (_gone, _failure, _near, _read) = (page == null && _listed.Count == 0, null, page?.Lines ?? [], page?.Read ?? []);
                Say();
                var at = _read.ToList().FindIndex(one => one.Id == _id);
                if (at < 0 || _read.Count - at > Each) return;
                await Task.Delay(TimeSpan.FromSeconds(4), _stop.Token);
                if (turn != _turn) return;
            }
        }
        catch (LogUnread e)
        {
            if (turn != _turn || _near.Count > 0) return;
            _failure = e.Message;
            Say();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Among all the lines of its service it is whole; the list may show only those that were searched for.</summary>
    private IReadOnlyList<LogRecord> Message
    {
        get
        {
            var at = _read.ToList().FindIndex(one => one.Id == _id);
            var alone = at < 0 ? Array.Empty<LogRecord>() : LogMessages.Of(_read).Message(at).Select(one => _near[one]).ToArray();
            var found = alone.Length > _listed.Count ? alone : _listed;
            return _service != null && found.Count > 0 && found[0].Service != _service ? Array.Empty<LogRecord>() : found;
        }
    }

    // MARK: What it shows

    private void Say()
    {
        var message = Message;
        var known = message.Count > 0 && _deployments.FirstOrDefault(one => $"{one.Id}".Equals(message[0].Deployment, StringComparison.OrdinalIgnoreCase)) is { } found ? found : null;
        var said = (string.Join(',', message.Select(one => one.Id)), known?.Id, _gone, message.Count == 0 ? _failure : null);
        if (!said.Equals(_said))
        {
            _said = said;
            var text = string.Join('\n', message.Select(one => LogText.Plain(one.Message))).TrimEnd();
            Head(message.Count == 0 ? null : message[0], text);
            _line.Children.Clear();
            if (message.Count > 0) Line(message[0], text, message.Count, known);
            else if (_failure is { } why && !_gone) _line.Children.Add(new EmptyWords(why, ("Try Again", () => _ = Look()), _on));
            else if (!_gone) foreach (var bone in new[] { Parts.Bone(double.NaN, _on), Parts.Bone(220, _on), Parts.Bone(160, _on), Parts.Bone(120, _on) }) _line.Children.Add(bone);
        }
        if (message.Count > 0 && message[0] is { Service: { } service, Deployment.Length: > 0 } && known == null && _asked != service) _ = Deployments(service);
        Around(message.Count > 0);
    }

    private void Head(LogRecord? line, string text)
    {
        var title = Text.Say(line != null ? LogText.Exact(line.At) : _gone ? "No longer kept" : "", "body", weight: FontWeights.SemiBold, on: _on).Digits();
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        _head.Children.Clear();
        _head.ColumnDefinitions.Clear();
        (_head.Padding, _head.ColumnSpacing) = (new(20, 0, 10, 0), 2);
        if (!Beside)
        {
            var back = Sign(Icons.ChevronLeft, "Back", _ways.Close);
            back.Margin = new(-10, 0, 4, 0);
            Put(back);
        }
        Put(title, takes: true);
        if (line != null)
        {
            Put(Parts.Copy(text.Replace("\n", "\r\n"), "Copy", _on));
            var more = Sign(Icons.Ellipsis, "More", null);
            more.Click += (_, _) =>
            {
                var menu = Parts.Menu();
                menu.Items.Add(Parts.Item("Copy Link", () => Parts.Take(new Uri(_installation.Address, Place.Address(_project.Project.Id, _project.Environment, _service, _id)).AbsoluteUri)));
                menu.Items.Add(Parts.Item("Copy as JSON", () => Parts.Take(line.Json(text, _project.Project.Id, _project.Environment, reads: true))));
                menu.ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
            };
            Put(more);
        }
        if (Beside) Put(Sign(Icons.X, "Close", _ways.Close));

        void Put(FrameworkElement part, bool takes = false)
        {
            Grid.SetColumn(part, _head.ColumnDefinitions.Count);
            _head.ColumnDefinitions.Add(new() { Width = takes ? new(1, GridUnitType.Star) : GridLength.Auto });
            _head.Children.Add(part);
        }

        Button Sign(string icon, string name, Action? act)
        {
            var button = Parts.Quiet(new Grid { Width = 32, Height = 32, Children = { Icons.Drawn(icon, icon == Icons.ChevronLeft ? 20 : 16, Inks.Of(icon == Icons.ChevronLeft ? "fg" : "fg-muted", _on)) } }, name, name);
            (button.Background, button.MinHeight, button.VerticalAlignment) = (Inks.Of("surface-2", _on), 32, VerticalAlignment.Center);
            if (act != null) button.Click += (_, _) => act();
            return button;
        }
    }

    private void Line(LogRecord line, string text, int count, Deployment? known)
    {
        // One space before a line is a habit of some programs.
        var plain = text.StartsWith(' ') && !text.StartsWith("  ", StringComparison.Ordinal) ? text[1..] : text;
        if (count > 1 || line.Line.Text != "")
        {
            var says = Text.Say(plain, "caption", on: _on);
            (says.FontFamily, says.TextWrapping, says.IsTextSelectionEnabled, says.LineHeight, says.VerticalAlignment) = (Text.Code, TextWrapping.Wrap, true, 20, VerticalAlignment.Top);
            _line.Children.Add(says);
        }
        if (line.Facts is { Count: > 0 } facts) _line.Children.Add(Group(facts.Select(fact => Fact(fact.Name, fact.Value, fact.Asked, mono: true))));
        var where = new List<Button>();
        if (_service == null) where.Add(Fact("Service", line.ServiceName, called: "service"));
        where.Add(Fact("Level", line.Level switch { "error" => "Error", "warn" => "Warning", "info" => "Info", "debug" => "Debug", _ => line.Level }, called: "level", asks: line.Level));
        if (line.Deployment != "")
        {
            (string, Action)? opens = known != null && line.Service is { } service ? ("Open Deployment", () => _ways.Deployment(service, known.Id)) : null;
            where.Add(Fact("Deployment", known?.Title(null, _deployments) ?? line.Deployment[..Math.Min(8, line.Deployment.Length)], called: "deployment", asks: line.Deployment, more: opens));
        }
        if (_replicas && line.Replica != "") where.Add(Fact("Replica", LogRecord.Name(line.Replica), called: "replica", asks: line.Replica));
        if (line.Stream != "stdout") where.Add(Fact("Stream", line.Stream, called: "stream"));
        _line.Children.Add(Group(where));

        static StackPanel Group(IEnumerable<Button> all)
        {
            var group = new StackPanel();
            foreach (var one in all) group.Children.Add(one);
            return group;
        }
    }

    /// <summary>Something known about the line. Pressing it offers what can be done with it: copy it, or look for others that have the same.</summary>
    /// <param name="called">What the search calls it, where that is another name.</param>
    /// <param name="asks">What the search looks for, where that is not what it says.</param>
    private Button Fact(string name, string value, bool asked = true, bool mono = false, string? called = null, string? asks = null, (string Name, Action Act)? more = null)
    {
        var (what, says) = (Text.Say(name, "caption", "fg-muted", on: _on), Text.Say(value, "caption", on: _on));
        foreach (var one in new[] { what, says })
        {
            if (mono) one.FontFamily = Text.Code;
            (one.TextWrapping, one.LineHeight, one.VerticalAlignment) = (TextWrapping.Wrap, 20, VerticalAlignment.Top);
        }
        Grid.SetColumn(says, 1);
        var line = new Grid { ColumnSpacing = 12, Padding = new(10, 3, 10, 3), ColumnDefinitions = { new() { Width = new(112) }, new() { Width = new(1, GridUnitType.Star) } }, Children = { what, says } };
        var button = Pressable(line, $"{name}, {value}");
        button.Click += (_, _) =>
        {
            var menu = Parts.Menu();
            if (more is var (does, act)) menu.Items.Add(Parts.Item(does, act));
            if (asked)
            {
                menu.Items.Add(Parts.Item("Show Only These", () => _ways.Narrow(LogQuery.Filter(called ?? name, asks ?? value))));
                menu.Items.Add(Parts.Item("Leave These Out", () => _ways.Narrow(LogQuery.Filter(called ?? name, asks ?? value, not: true))));
            }
            menu.Items.Add(Parts.Item("Copy", () => Parts.Take(value)));
            menu.ShowAt(button, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        };
        return button;
    }

    /// <summary>A line that goes a little further than its words, and shows its ground under the pointer.</summary>
    private Button Pressable(FrameworkElement line, string name)
    {
        var button = Parts.Quiet(line, name);
        (button.Background, button.CornerRadius, button.MinHeight, button.Margin, button.HorizontalAlignment) = (Inks.Of("surface-2", _on), new(DesignTokens.Corner("xs")), 0, new(-10, 0, -10, 0), HorizontalAlignment.Stretch);
        return button;
    }

    /// <summary>The deployment that wrote it is called by what it brought.</summary>
    private async Task Deployments(Guid service)
    {
        _asked = service;
        if (await _installation.Ask(service, "deployments", _project.Environment, Answers.Default.IReadOnlyListDeployment) is not { } all || _asked != service) return;
        _deployments = all;
        Say();
    }

    // MARK: What came around it

    private void Around(bool shown)
    {
        var messages = LogMessages.Of(_read);
        var firsts = shown && _shows ? Enumerable.Range(0, _read.Count).Where(messages.Begins).ToArray() : [];
        var at = _read.ToList().FindIndex(one => one.Id == _id);
        // The line it is reached by may be any of the message's.
        var here = Array.FindLastIndex(firsts, one => one <= at);
        var lines = at < 0 || here < 0 || firsts.Length < 2 ? Array.Empty<LogLine>() : firsts[Math.Max(0, here - Each)..Math.Min(firsts.Length, here + Each + 1)].Select(one => _read[one]).ToArray();
        var said = (string.Join(',', lines.Select(line => line.Id)), lines.Length == 0 ? 0 : _read[firsts[here]].Id, _searched);
        if (said.Equals(_saidAround)) return;
        _saidAround = said;
        _around.Children.Clear();
        _around.Visibility = lines.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (lines.Length == 0) return;
        var title = Text.Say("Before and After", "body", weight: FontWeights.SemiBold, on: _on);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level3);
        var head = new Grid { MinHeight = 32, Children = { title } };
        if (_searched)
        {
            var word = Text.Say("Show All", "caption", "fg-muted", FontWeights.Medium, _on);
            var all = Parts.Quiet(new Border { Padding = new(10, 0, 10, 0), Child = word }, "Show All");
            (all.Background, all.MinHeight, all.CornerRadius, all.HorizontalAlignment, all.Margin) = (Inks.Of("surface-2", _on), 28, new(14), HorizontalAlignment.Right, new(0, 0, -10, 0));
            all.Click += (_, _) => _ways.All();
            head.Children.Add(all);
        }
        _around.Children.Add(head);
        var rows = new StackPanel();
        foreach (var line in lines) rows.Children.Add(Near(line, line.Id == _read[firsts[here]].Id));
        _around.Children.Add(rows);
    }

    private Button Near(LogLine line, bool current)
    {
        var (time, says) = (Text.Say(Format.Time(line.At), "caption", "fg-subtle", on: _on), Text.Say("", "caption", current ? "fg" : "fg-muted", on: _on));
        (time.FontFamily, says.FontFamily) = (Text.Code, Text.Code);
        // One row of it, however much there is.
        var text = line.Text.ReplaceLineEndings(" ");
        says.Inlines.Add(new Run { Text = text[..Math.Min(400, text.Length)] });
        if (line.Fields.Count > 0) says.Inlines.Add(new Run { Text = string.Concat(line.Fields.Select(field => $"  {field.Name}={field.Value}")), Foreground = Inks.Of("fg-subtle", _on) });
        Grid.SetColumn(says, 1);
        var row = new Grid { MinHeight = 24, Padding = new(10, 0, 10, 0), ColumnSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } }, Children = { time, says } };
        var all = new Grid { Children = { row }, CornerRadius = new(DesignTokens.Corner("xs")), Background = current ? Inks.Of("surface-2", _on) : null };
        if (line.Fails) all.Children.Add(new Rectangle { Width = 3, Fill = Inks.Of("danger", _on), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 2, 0, 2) });
        var button = Pressable(all, line.Spoken);
        if (current) AutomationProperties.SetItemStatus(button, "Open");
        button.Click += (_, _) => _ways.Open(line.Id);
        return button;
    }

    /// <summary>What could not be read, in the place of the line.</summary>
    private sealed partial class EmptyWords : StackPanel
    {
        public EmptyWords(string why, (string Name, Action Go) way, Ground on)
        {
            (Spacing, Margin) = (14, new(0, 8, 0, 0));
            Children.Add(Text.Say(why, "body", "fg-muted", on: on));
            var again = Parts.Pill(way.Name);
            again.HorizontalAlignment = HorizontalAlignment.Left;
            again.Click += (_, _) => way.Go();
            Children.Add(again);
        }
    }
}
