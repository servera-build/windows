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
using Servera.Look;

namespace Servera.Log;

/// <summary>All that is known about an open line. It stands beside the list on a pane of its own, or over it where both have no room.</summary>
internal abstract partial class LogSide : UserControl
{
    private readonly Action<string> _narrow;
    private readonly Action _close;
    private readonly Grid _all, _head = new() { Height = 56, Padding = new(20, 0, 10, 0), ColumnSpacing = 2 };
    private readonly ScrollViewer _way;

    /// <param name="narrow">The search with one more condition.</param>
    /// <param name="beside">It stands beside the list, not over it.</param>
    protected LogSide(string name, Action<string> narrow, Action close, bool beside)
    {
        (_narrow, _close, Beside, On) = (narrow, close, beside, beside ? Ground.Pane : Ground.Page);
        _way = new() { Content = new Grid { Children = { new StackPanel { Margin = new(20, 0, 20, 32), Children = { Said, Around } } } }, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };
        _all = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new(1, GridUnitType.Star) } }, Children = { _head, _way } };
        Grid.SetRow(_way, 1);
        // Over the list it has the keys, and they move what it says.
        if (!beside) (_way.IsTabStop, _way.UseSystemFocusVisuals, _way.FocusVisualMargin) = (true, true, new(4, -8, 4, 4));
        _way.Named(name);
        (_all.Background, _all.CornerRadius) = beside ? (Inks.Of("pane"), new CornerRadius(DesignTokens.Corner("card"))) : (Inks.Of("bg"), default(CornerRadius));
        Content = _all;
        this.Named(name);
    }

    public bool Beside { get; }

    /// <summary>The keys go on in it.</summary>
    public bool Take() => _way.Focus(FocusState.Programmatic);

    /// <summary>What lies over it: the bar, where it has the whole page.</summary>
    public double Under { set => _all.Padding = new(0, value, 0, 0); }

    protected Ground On { get; }

    /// <summary>What it says, and under it lines that were written around it.</summary>
    protected StackPanel Said { get; } = new() { Spacing = 20 };
    protected StackPanel Around { get; } = new() { Spacing = 4, Margin = new(0, 28, 0, 0), Visibility = Visibility.Collapsed };

    /// <summary>Nobody looks at it any more.</summary>
    public virtual void Close() { }

    /// <summary>Another one is read from its beginning.</summary>
    protected void Begin() => _way.ChangeView(null, 0, null, disableAnimation: true);

    // MARK: What it is made of

    /// <param name="signs">What can be done with it.</param>
    protected void Head(string title, params IEnumerable<Button> signs)
    {
        var says = Text.Say(title, "body", weight: FontWeights.SemiBold, on: On).Digits();
        AutomationProperties.SetHeadingLevel(says, AutomationHeadingLevel.Level2);
        _head.Children.Clear();
        _head.ColumnDefinitions.Clear();
        if (!Beside)
        {
            var back = Sign(Icons.ChevronLeft, "Back", _close);
            back.Margin = new(-10, 0, 4, 0);
            Put(back);
        }
        Put(says, takes: true);
        foreach (var sign in signs) Put(sign);
        if (Beside) Put(Sign(Icons.X, "Close", _close));

        void Put(FrameworkElement part, bool takes = false)
        {
            Grid.SetColumn(part, _head.ColumnDefinitions.Count);
            _head.ColumnDefinitions.Add(new() { Width = takes ? new(1, GridUnitType.Star) : GridLength.Auto });
            _head.Children.Add(part);
        }
    }

    protected Button Sign(string icon, string name, Action? act)
    {
        var back = icon == Icons.ChevronLeft;
        var button = Parts.Quiet(new Grid { Width = 32, Height = 32, Children = { Icons.Drawn(icon, back ? 20 : 16, Inks.Of(back ? "fg" : "fg-muted", On)) } }, name, name);
        (button.Background, button.MinHeight, button.VerticalAlignment) = (Inks.Of("surface-2", On), 32, VerticalAlignment.Center);
        if (act != null) button.Click += (_, _) => act();
        return button;
    }

    /// <summary>What was written, in full.</summary>
    protected TextBlock Message(string text)
    {
        var says = Text.Say(text, "caption", on: On);
        (says.FontFamily, says.TextWrapping, says.IsTextSelectionEnabled, says.LineHeight, says.VerticalAlignment) = (Text.Code, TextWrapping.Wrap, true, 20, VerticalAlignment.Top);
        return says;
    }

    protected static StackPanel Group(IEnumerable<Button> all)
    {
        var group = new StackPanel();
        foreach (var one in all) group.Children.Add(one);
        return group;
    }

    /// <summary>Something known about it. Pressing it offers what can be done with it: copy it, or look for others that have the same.</summary>
    /// <param name="like">The search that finds others like it; a - before it leaves them out.</param>
    protected Button Fact(string name, string value, string? like = null, bool mono = false, (string Name, Action Act)? more = null)
    {
        var (what, says) = (Text.Say(name, "caption", "fg-muted", on: On), Text.Say(value, "caption", on: On));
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
            if (like != null)
            {
                menu.Items.Add(Parts.Item("Show Only These", () => _narrow(like)));
                menu.Items.Add(Parts.Item("Leave These Out", () => _narrow($"-{like}")));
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
        (button.Background, button.CornerRadius, button.MinHeight, button.Margin, button.HorizontalAlignment) = (Inks.Of("surface-2", On), new(DesignTokens.Corner("xs")), 0, new(-10, 0, -10, 0), HorizontalAlignment.Stretch);
        return button;
    }

    /// <summary>Lines that were written around it. Pressing one opens it.</summary>
    /// <param name="current">The one that is open.</param>
    /// <param name="all">A way to all of them.</param>
    protected void Near(string title, IReadOnlyList<LogLine> lines, long? current, Action<long> open, (string Name, Action Act)? all = null)
    {
        var keys = Around.Keys();
        Around.Children.Clear();
        Around.Visibility = lines.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (lines.Count == 0) return;
        var says = Text.Say(title, "body", weight: FontWeights.SemiBold, on: On);
        AutomationProperties.SetHeadingLevel(says, AutomationHeadingLevel.Level3);
        var head = new Grid { MinHeight = 32, Children = { says } };
        if (all is var (name, act))
        {
            var word = Text.Say(name, "caption", "fg-muted", FontWeights.Medium, On);
            var way = Parts.Quiet(new Border { Padding = new(10, 0, 10, 0), Child = word }, name);
            (way.Background, way.MinHeight, way.CornerRadius, way.HorizontalAlignment, way.Margin) = (Inks.Of("surface-2", On), 28, new(14), HorizontalAlignment.Right, new(0, 0, -10, 0));
            way.Click += (_, _) => act();
            head.Children.Add(way);
        }
        Around.Children.Add(head);
        var rows = lines.Select(line => Near(line, line.Id == current, open)).ToArray();
        Around.Children.Add(Group(rows));
        if (keys == FocusState.Unfocused || lines.ToList().FindIndex(line => line.Id == current) is not (>= 0 and var here)) return;
        // They go on from the line that was opened with them.
        Around.UpdateLayout();
        rows[here].Focus(keys);
    }

    private Button Near(LogLine line, bool current, Action<long> open)
    {
        var (time, says) = (Text.Say(Format.Time(line.At), "caption", "fg-subtle", on: On), Text.Say("", "caption", current ? "fg" : "fg-muted", on: On));
        (time.FontFamily, says.FontFamily) = (Text.Code, Text.Code);
        // One row of it, however much there is.
        var text = line.Text.ReplaceLineEndings(" ");
        says.Inlines.Add(new Run { Text = text[..Math.Min(400, text.Length)] });
        if (line.Fields.Count > 0) says.Inlines.Add(new Run { Text = string.Concat(line.Fields.Select(field => $"  {field.Name}={field.Value}")), Foreground = Inks.Of("fg-subtle", On) });
        Grid.SetColumn(says, 1);
        var row = new Grid { MinHeight = 24, Padding = new(10, 0, 10, 0), ColumnSpacing = 12, ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } }, Children = { time, says } };
        var all = new Grid { Children = { row }, CornerRadius = new(DesignTokens.Corner("xs")), Background = current ? Inks.Of("surface-2", On) : null };
        if (line.Fails) all.Children.Add(new Rectangle { Width = 3, Fill = Inks.Of("danger", On), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 2, 0, 2) });
        var button = Pressable(all, line.Spoken);
        if (current) AutomationProperties.SetItemStatus(button, "Open");
        button.Click += (_, _) => open(line.Id);
        return button;
    }

    /// <summary>That there is nothing, in the place of what would be said.</summary>
    protected FrameworkElement Nothing(string why, (string Name, Action Go)? way = null)
    {
        var all = new StackPanel { Spacing = 14, Margin = new(0, 8, 0, 0), Children = { Text.Say(why, "body", "fg-muted", on: On) } };
        if (way is not var (name, go)) return all;
        var again = Parts.Pill(name);
        again.HorizontalAlignment = HorizontalAlignment.Left;
        again.Click += (_, _) => go();
        all.Children.Add(again);
        return all;
    }
}
