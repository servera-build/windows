using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Servera.Core;

namespace Servera.Look;

/// <summary>One grey ground with rows, a hairline between them.</summary>
internal sealed partial class Pane : StackPanel
{
    public Pane(params IEnumerable<UIElement> rows)
    {
        (Background, CornerRadius) = (Inks.Of("pane"), new(DesignTokens.Corner("card")));
        foreach (var row in rows) Add(row);
    }

    public void Add(UIElement row)
    {
        if (Children.Count > 0) Children.Add(Parts.Hairline(Ground.Pane));
        Children.Add(row);
    }
}

/// <summary>
/// A row of a pane: how it is, what it is with what else is known under it, and a value at its end. It opens something, or folds
/// out what belongs to it.
/// </summary>
internal sealed partial class Row : UserControl
{
    public const double Tall = 52;
    private readonly StackPanel _all = new();
    private readonly TextBlock? _value;
    private readonly Run _title;
    private bool _folded;

    /// <param name="lead">A dot, or <see cref="NoDot"/> among rows that have one.</param>
    /// <param name="open">What a press does. Its arrow says that it leads somewhere.</param>
    /// <param name="folds">What a press folds out under it instead.</param>
    /// <param name="folded">That is out from the start.</param>
    /// <param name="turned">It was folded out, or in again.</param>
    /// <param name="aligned">Its value ends where those of rows with an arrow end.</param>
    /// <param name="before">In quiet words before what it is.</param>
    public Row(string title, FrameworkElement? lead = null, string? note = null, bool bad = false, string? value = null, Action? open = null,
        Func<UIElement>? folds = null, bool folded = false, Action<bool>? turned = null, bool aligned = false, string? before = null)
    {
        var line = new Grid { MinHeight = Tall, Padding = new(20, 10, 20, 10), ColumnSpacing = 16 };
        if (lead != null) Put(lead, GridLength.Auto);
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var says = Wrapped(Text.Say(title, "body", weight: FontWeights.Medium, on: Ground.Pane));
        _title = (Run)says.Inlines[^1];
        if (before != null) says.Inlines.Insert(0, new Run { Text = $"{before} ", FontWeight = FontWeights.Normal, Foreground = Inks.Of("fg-muted", Ground.Pane) });
        words.Children.Add(says);
        if (note != null) words.Children.Add(Wrapped(Text.Say(note, "caption", bad ? "danger" : "fg-muted", on: Ground.Pane)));
        Put(words, new(1, GridUnitType.Star));
        if (value != null) Put(_value = Text.Say(value, "body", "fg-muted", on: Ground.Pane).Digits(), GridLength.Auto);
        var turn = new RotateTransform();
        if (open != null || folds != null)
        {
            var arrow = Icons.Drawn(folds == null ? Icons.ChevronRight : Icons.ChevronDown, 16, Inks.Of("fg-subtle", Ground.Pane));
            (arrow.Margin, arrow.RenderTransform, arrow.RenderTransformOrigin) = (new(0, 0, -4, 0), turn, new(0.5, 0.5));
            Put(arrow, GridLength.Auto);
        }
        else if (aligned) Put(new Border { Width = 12 }, GridLength.Auto);
        Content = _all;
        if (open == null && folds == null) { _all.Children.Add(line); return; }
        var button = new Button { Style = (Style)Application.Current.Resources["Row"], Background = Inks.Of("surface-2", Ground.Pane), Content = line }
            .Named(string.Join(", ", new[] { before == null ? title : $"{before} {title}", note, value }.Where(one => one is not (null or ""))));
        button.Click += (_, _) => { if (folds == null) open!(); else { Fold(!_folded, "surface"); turned?.Invoke(_folded); } };
        _all.Children.Add(button);
        if (folds != null) Fold(folded, null);

        void Put(FrameworkElement part, GridLength width)
        {
            Grid.SetColumn(part, line.ColumnDefinitions.Count);
            line.ColumnDefinitions.Add(new() { Width = width });
            line.Children.Add(part);
        }

        void Fold(bool on, string? time)
        {
            _folded = on;
            while (_all.Children.Count > 1) _all.Children.RemoveAt(1);
            if (on) _all.Children.Add(folds!());
            _ = Motion.To(turn, "Angle", on ? 180 : 0, time);
            if (on && time != null) _ = Motion.To(_all.Children[1], "Opacity", 1, time, from: 0);
            AutomationProperties.SetItemStatus(button, on ? "Open" : "Closed");
        }
    }

    /// <summary>What it is, said otherwise while it is folded out.</summary>
    public string Title { set => _title.Text = value; }

    public string Value { set { if (_value != null) _value.Text = value; } }

    /// <summary>Its words stand under those of rows with a dot.</summary>
    public static FrameworkElement NoDot() => new Border { Width = 8 };

    /// <summary>More of the same.</summary>
    public static Button More(string title, Action show, bool dots = false)
    {
        var text = Text.Say(title, "body", dots ? "fg-muted" : "fg", FontWeights.Medium, Ground.Pane);
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["Row"],
            Background = Inks.Of("surface-2", Ground.Pane),
            Content = new Grid { MinHeight = Tall, Padding = new(dots ? 44 : 20, 10, 20, 10), Children = { text } },
        }.Named(title);
        button.Click += (_, _) => show();
        return button;
    }

    private static TextBlock Wrapped(TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        return text;
    }
}
