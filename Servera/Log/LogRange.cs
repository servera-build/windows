using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Servera.Core;
using Servera.Core.Log;
using Servera.Look;
using Windows.System;

namespace Servera.Log;

/// <summary>
/// What the lines cover, in words, and the way to change it: one of the usual spans back from now, or one set by day and time. A
/// chosen one can be left with one press.
/// </summary>
internal sealed partial class LogRange : UserControl
{
    private readonly Action<LogSpan?> _change;
    private readonly TextBlock _name = Text.Say("", "body", weight: FontWeights.Medium).Digits();
    private readonly FrameworkElement _arrow = Icons.Drawn(Icons.ChevronDown, 16, Inks.Of("fg-muted"));
    private readonly StackPanel _words;
    private readonly Button _open, _clear;
    private LogSpan _span = new("1h");
    private bool _chosen;

    /// <param name="change">Given nothing, it goes back as far as it needs to.</param>
    public LogRange(Action<LogSpan?> change)
    {
        _change = change;
        _words = new() { Orientation = Orientation.Horizontal, Spacing = 6, Height = 36, Children = { _name, _arrow } };
        _open = new Button { Content = _words, CornerRadius = new(18) }.Bare();
        _open.Click += (_, _) => Menu().ShowAt(_open, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        _clear = new Button { Content = new Grid { Width = 30, Height = 36, Children = { Icons.Drawn(Icons.X, 16, Inks.Of("fg-muted")) } }, Margin = new(0, 0, 4, 0), CornerRadius = new(15) }.Bare().Named("Clear Range");
        ToolTipService.SetToolTip(_clear, "Clear Range");
        _clear.Click += (_, _) => { _open.Focus(FocusState.Programmatic); _change(null); };
        var ground = new Border { CornerRadius = new(18), Background = Inks.Of("surface-2"), Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _open, _clear } } };
        ground.PointerEntered += (_, _) => ground.Background = Inks.Of("surface-3");
        ground.PointerExited += (_, _) => ground.Background = Inks.Of("surface-2");
        (Content, IsTabStop) = (ground, false);
        Show(_span, false);
    }

    public void Show(LogSpan span, bool chosen)
    {
        (_span, _chosen) = (span, chosen);
        _name.Text = span.Name(DateTimeOffset.Now);
        _words.Margin = new(16, 0, chosen ? 2 : 12, 0);
        _arrow.Visibility = chosen ? Visibility.Collapsed : Visibility.Visible;
        _clear.Visibility = chosen ? Visibility.Visible : Visibility.Collapsed;
        _open.Named($"Range: {_name.Text}");
    }

    private MenuFlyout Menu()
    {
        var menu = Parts.Menu();
        foreach (var (span, name) in _span.Offered) menu.Items.Add(Parts.Check(name, span.Back == _span.Back, () => _change(span)));
        menu.Items.Add(Parts.Check("Custom…", _chosen && _span.Back == null, () =>
        {
            Flyout? over = null;
            over = Parts.Over(new LogSpanForm(_span, span => { over!.Hide(); _change(span); }), 296);
            over.ShowAt(this);
        }));
        return menu;
    }
}

/// <summary>
/// Two times, each a day and a clock. The first day pressed is taken whole; a later one ends the span. One that ends now goes on
/// with the time.
/// </summary>
internal sealed partial class LogSpanForm : UserControl
{
    private const double Cell = 32;
    private readonly DateTimeOffset _now = DateTimeOffset.Now;
    private readonly TextBlock _title = Text.Say("", "body", weight: FontWeights.SemiBold, on: Ground.Over);
    private readonly Button _later = Turning(Icons.ChevronRight, "Next Month"), _show = Parts.Pill("Show", main: true);
    private readonly Grid _days = new() { RowSpacing = 2 };
    private readonly Moment _begins, _ends;
    private DateTimeOffset _from, _until;
    private DateTime _month;
    /// <summary>The next day that is pressed begins a span.</summary>
    private bool _first = true;

    public LogSpanForm(LogSpan span, Action<LogSpan> done)
    {
        _until = span.End ?? _now;
        _from = span.Start(_now);
        // Back from now it begins on a whole minute.
        if (span.Back != null) _from = _from.AddTicks(-(_from.Ticks % TimeSpan.TicksPerMinute));
        _month = Month(_until.LocalDateTime);

        var earlier = Turning(Icons.ChevronLeft, "Previous Month");
        earlier.Click += (_, _) => { _month = _month.AddMonths(-1); Say(); };
        _later.Click += (_, _) => { _month = _month.AddMonths(1); Say(); };
        var head = new Grid { Margin = new(4, 0, 0, 0), ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto } }, Children = { _title, earlier, _later } };
        Grid.SetColumn(earlier, 1);
        Grid.SetColumn(_later, 2);
        for (var i = 0; i < 7; i++) _days.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });

        _begins = new("From", minute => { _from = LogSpan.At(minute, Start); Say(); });
        _ends = new("Until", minute => { _until = LogSpan.At(minute, Last); Say(); });
        (_show.Content as Border)!.Child.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        (_show.HorizontalAlignment, _show.Margin) = (HorizontalAlignment.Stretch, new(0, 16, 0, 0));
        _show.Click += (_, _) => Done();
        var times = new StackPanel { Spacing = 8, Margin = new(0, 12, 0, 0), Children = { _begins, _ends } };
        Content = new StackPanel { Margin = new(16), Children = { head, _days, times, _show } };
        KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter && _show.IsEnabled) { e.Handled = true; Done(); } };
        Say();

        // What ends now goes on.
        void Done() => done(new(LogSpan.Text(_from), _until == _now ? null : LogSpan.Text(_until)));
    }

    private DateTime Start => _from.LocalDateTime.Date;
    /// <summary>A span that ends at midnight ends with the day before.</summary>
    private DateTime Last => _until.LocalDateTime.AddMilliseconds(-1).Date;

    private static DateTime Month(DateTime day) => new(day.Year, day.Month, 1);

    private static Button Turning(string icon, string name)
    {
        var button = Parts.Round(icon, name);
        button.Background = Inks.Of("surface-2", Ground.Over);
        return button;
    }

    private void Say()
    {
        _title.Text = _month.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        _later.IsEnabled = _month.AddMonths(1) <= _now.LocalDateTime;
        _show.IsEnabled = _from < _until;
        _begins.Say(Start, _from);
        _ends.Say(Last, _until);
        // The keys stay on the day that was pressed.
        var taken = _days.Children.OfType<Button>().FirstOrDefault(one => one.FocusState != FocusState.Unfocused)?.Tag;
        _days.Children.Clear();
        _days.RowDefinitions.Clear();
        foreach (var name in new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" })
        {
            var word = Text.Say(name, "micro", "fg-subtle", on: Ground.Over);
            (word.HorizontalAlignment, word.Margin) = (HorizontalAlignment.Center, new(0, 8, 0, 4));
            Put(word, _days.Children.Count, 0);
        }
        var lead = ((int)_month.DayOfWeek + 6) % 7;
        for (var day = _month; day.Month == _month.Month; day = day.AddDays(1))
        {
            var at = lead + day.Day - 1;
            if (Band(day, at % 7) is { } band) Put(band, at % 7, at / 7 + 1);
            var one = Day(day);
            Put(one, at % 7, at / 7 + 1);
            if (taken?.Equals(day) == true) one.Loaded += (_, _) => one.Focus(FocusState.Programmatic);
        }

        void Put(FrameworkElement part, int column, int row)
        {
            while (_days.RowDefinitions.Count <= row) _days.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(part, column);
            Grid.SetRow(part, row);
            _days.Children.Add(part);
        }
    }

    private Button Day(DateTime day)
    {
        var end = day == Start || day == Last;
        var number = Text.Say($"{day.Day}", "caption", end ? "accent-fg" : "fg", end ? FontWeights.Medium : FontWeights.Normal, Ground.Over).Digits();
        number.HorizontalAlignment = HorizontalAlignment.Center;
        var disc = new Border { Width = Cell, Height = Cell, CornerRadius = new(Cell / 2), Background = end ? Inks.Of("accent") : null, HorizontalAlignment = HorizontalAlignment.Center, Child = number };
        var button = new Button { Content = disc, Tag = day, CornerRadius = new(Cell / 2), IsEnabled = day <= _now.LocalDateTime, Opacity = day <= _now.LocalDateTime ? 1 : 0.3 }.Bare().Named(Format.Date(new DateTimeOffset(day)));
        if (day >= Start && day <= Last) AutomationProperties.SetItemStatus(button, "Chosen");
        button.Click += (_, _) =>
        {
            if (_first || day < Start) (_from, _first) = (new(day), false); else _first = true;
            var end = LogSpan.At(1440, day);
            _until = end < _now ? end : _now;
            Say();
        };
        return button;
    }

    /// <summary>Under the discs, from the middle of the first day to the middle of the last.</summary>
    private Grid? Band(DateTime day, int column)
    {
        if (Start == Last || day < Start || day > Last) return null;
        var (opens, closes) = (column == 0 ? Cell / 2 : 0, column == 6 ? Cell / 2 : 0);
        var band = new Grid { Height = Cell, ColumnDefinitions = { new(), new() } };
        if (day != Start) band.Children.Add(new Border { Background = Inks.Of("surface-3", Ground.Over), CornerRadius = new(opens, 0, 0, opens) });
        if (day != Last)
        {
            var after = new Border { Background = Inks.Of("surface-3", Ground.Over), CornerRadius = new(0, closes, closes, 0) };
            Grid.SetColumn(after, 1);
            band.Children.Add(after);
        }
        return band;
    }

    /// <summary>One end of the span: its day as chosen above, and its time as it is typed.</summary>
    private sealed partial class Moment : UserControl
    {
        private readonly TextBlock _day = Text.Say("", "body", on: Ground.Over);
        private readonly TextBox _time;
        private readonly Border _ground;
        private string _said = "";

        public Moment(string label, Action<int> change)
        {
            _time = new TextBox { Style = (Style)Application.Current.Resources["Line"], FontFamily = Text.Inter, FontSize = DesignTokens.Type("body"), Foreground = Inks.Of("fg", Ground.Over), TextAlignment = TextAlignment.Center }.Named($"{label}, time");
            _ground = new() { Width = 76, Height = 36, Padding = new(6, 0, 6, 0), CornerRadius = new(DesignTokens.Corner("control")), BorderThickness = new(1.5), Background = Inks.Of("field", Ground.Over), Child = _time };
            Edge(false);
            _time.GotFocus += (_, _) => Edge(false);
            _time.TextChanged += (_, _) =>
            {
                if (_time.FocusState == FocusState.Unfocused || _time.Text == _said) return;
                var minute = LogSpan.Clock(_time.Text);
                Edge(minute == null);
                if (minute is { } at) change(at);
            };
            _time.LostFocus += (_, _) => { _time.Text = _said; Edge(false); };
            var name = Text.Say(label, "body", "fg-muted", on: Ground.Over);
            name.Width = 48;
            var line = new Grid { ColumnSpacing = 8, Margin = new(4, 0, 0, 0), ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Children = { name, _day, _ground } };
            Grid.SetColumn(_day, 1);
            Grid.SetColumn(_ground, 2);
            Content = line;
        }

        public void Say(DateTime day, DateTimeOffset at)
        {
            _day.Text = Format.ShortDate(new DateTimeOffset(day));
            _said = at.LocalDateTime == day.AddDays(1) ? "24:00" : Format.Clock(at);
            if (_time.FocusState == FocusState.Unfocused) _time.Text = _said;
        }

        /// <summary>What cannot be read has a red edge.</summary>
        private void Edge(bool wrong) => _ground.BorderBrush = Inks.Of(wrong ? "danger" : _time.FocusState == FocusState.Unfocused ? "field" : "fg", Ground.Over);
    }
}
