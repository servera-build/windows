using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Servera.Core;
using Servera.Core.Log;
using Servera.Look;
using Windows.System;

namespace Servera.Log;

/// <summary>
/// The search over the lines. It searches while someone types, once the last word can be read, and offers tags, fields and their
/// values.
/// </summary>
internal sealed partial class LogSearch : UserControl
{
    private const double Tall = 34, Air = 6;
    /// <summary>How long after the last key it searches by itself, and how long an answer may take before it says so.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(350), Slow = TimeSpan.FromMilliseconds(250);
    private readonly LogVocabulary? _known;
    private readonly Action<string> _search;
    private readonly TextBox _text;
    private readonly TextBlock _prompt = Text.Say("Search", "body", "fg-subtle");
    private readonly Border _ground;
    private readonly FrameworkElement _glass = Icons.Drawn(Icons.Search, 16, Inks.Of("fg-subtle"));
    private readonly ProgressRing _ring = new() { Width = 14, Height = 14, MinWidth = 0, MinHeight = 0, IsActive = false, Foreground = Inks.Of("fg-subtle") };
    private readonly Button _clear;
    private readonly StackPanel _rows = new() { Margin = new(Air) };
    private readonly ScrollViewer _way;
    private readonly Popup _list;
    private readonly DispatcherTimer _pause = new() { Interval = Pause }, _slow = new() { Interval = Slow };
    private IReadOnlyList<LogOffer> _offers = Array.Empty<LogOffer>();
    /// <summary>The offer someone went to; without one, the first is meant while a tag is written.</summary>
    private int? _active;
    /// <summary>What was put into the field, and not typed.</summary>
    private string? _put;

    /// <param name="known">What it offers; without, it is a search of words only.</param>
    public LogSearch(LogVocabulary? known, Action<string> search)
    {
        (_known, _search) = (known, search);
        _text = new TextBox { Style = (Style)Application.Current.Resources["Line"], FontFamily = Text.Code, FontSize = DesignTokens.Type("caption"), Foreground = Inks.Of("fg"), IsSpellCheckEnabled = false }.Named("Search");
        _prompt.IsHitTestVisible = false;
        _clear = Parts.Quiet(new Grid { Width = 28, Height = 28, Children = { Icons.Drawn(Icons.X, 16, Inks.Of("fg-muted")) } }, "Clear Search", "Clear Search");
        (_clear.MinHeight, _clear.Visibility, _clear.VerticalAlignment) = (28, Visibility.Collapsed, VerticalAlignment.Center);
        _clear.Click += (_, _) => { Put(""); Run(); _text.Focus(FocusState.Programmatic); };
        var line = new Grid { ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, ColumnSpacing = 10, Children = { new Grid { Width = 16, Height = 16, Children = { _glass, _ring } }, _text, _prompt, _clear } };
        foreach (var part in new FrameworkElement[] { _text, _prompt }) Grid.SetColumn(part, 1);
        Grid.SetColumn(_clear, 2);
        _ground = new() { Height = 36, CornerRadius = new(18), Padding = new(12.5, 0, 2.5, 0), BorderThickness = new(1.5), Child = line };
        // Also beside its words it is the field.
        _ground.Tapped += (_, _) => { _text.Focus(FocusState.Programmatic); Offer(); };
        _way = new() { Content = _rows, MaxHeight = 320, Width = 288, HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };
        _list = new() { VerticalOffset = 44, Child = Parts.Raised(_way, "menu").Named("Suggestions") };
        Content = new Grid { Children = { _ground, _list } };
        (MaxWidth, IsTabStop) = (560, false);

        _text.TextChanged += (_, _) => Typed();
        _text.PreviewKeyDown += Key;
        _text.GotFocus += (_, _) => { Wear(true); Offer(); };
        _text.LostFocus += (_, _) => { Wear(false); Close(); };
        _pause.Tick += (_, _) => Run();
        _slow.Tick += (_, _) => Turn(true);
        Unloaded += (_, _) => { _pause.Stop(); Close(); Busy = false; };
        Wear(false);
    }

    /// <summary>What is searched for. Set from elsewhere, by a line's field or a link, it is written into the field.</summary>
    public string Value
    {
        get;
        set
        {
            // What is typed and not searched for yet stays.
            if (field == value) return;
            field = value;
            if (_text.Text.Trim() != value) Put(value);
        }
    } = "";

    /// <summary>The answer is taking a moment.</summary>
    public bool Busy
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (value) _slow.Start(); else Turn(false);
        }
    }

    public void Take()
    {
        _text.Focus(FocusState.Programmatic);
        _text.SelectAll();
    }

    private void Turn(bool on)
    {
        _slow.Stop();
        (_ring.IsActive, _glass.Opacity) = (on, on ? 0 : 1);
    }

    private void Wear(bool taken) => (_ground.Background, _ground.BorderBrush) = (Inks.Of(taken ? "bg" : "field"), Inks.Of(taken ? "fg" : "field"));

    // MARK: What is written

    private void Put(string text)
    {
        _pause.Stop();
        if (_text.Text == text) return;
        _put = text;
        _text.Text = text;
        _text.SelectionStart = text.Length;
        Signs();
    }

    private void Signs()
    {
        var any = _text.Text != "";
        _prompt.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        _clear.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Typed()
    {
        var text = _text.Text;
        // It is told of a change a moment after it.
        var put = _put;
        _put = null;
        if (put == text) return;
        // What some keyboards make of a quote.
        if (text.AsSpan().ContainsAny('“', '”'))
        {
            var at = _text.SelectionStart;
            _text.Text = text.Replace('“', '"').Replace('”', '"');
            _text.SelectionStart = at;
            return;
        }
        Signs();
        _active = null;
        Offer();
        _pause.Stop();
        if (text.Trim() != Value && (_known == null || LogQuery.Readable(text, _known))) _pause.Start();
    }

    private void Run()
    {
        _pause.Stop();
        var q = _text.Text.Trim();
        if (q == Value) return;
        Value = q;
        _search(q);
    }

    // MARK: What it offers

    /// <summary>Enter takes this one: while a tag is written the first; a plain word means itself.</summary>
    private int? Meant => _offers.Count == 0 ? null : _active is { } active ? Math.Min(active, _offers.Count - 1) : LogQuery.LastWord(_text.Text) is ['@', ..] or ['-', '@', ..] ? 0 : null;

    private void Offer()
    {
        if (_known == null || _text.FocusState == FocusState.Unfocused) return;
        _offers = LogQuery.Offers(_text.Text, _known);
        _rows.Children.Clear();
        foreach (var offer in _offers)
        {
            var words = Text.Say(offer.Text, "caption", on: Ground.Over);
            words.FontFamily = Text.Code;
            var at = _rows.Children.Count;
            // The keys stay in the field.
            var row = new Button { Content = new Border { Height = Tall, Padding = new(10, 0, 10, 0), Child = words }, CornerRadius = new(10), IsTabStop = false, AllowFocusOnInteraction = false }.Bare().Named(offer.Text);
            row.Click += (_, _) => Take(offer);
            // A pointer that only happens to be there means nothing.
            row.PointerMoved += (_, _) => { if (_active != at) { _active = at; Light(); } };
            _rows.Children.Add(row);
        }
        _way.ChangeView(null, 0, null, disableAnimation: true);
        Light();
        _list.IsOpen = _offers.Count > 0;
    }

    private void Light()
    {
        var meant = Meant;
        for (var i = 0; i < _rows.Children.Count; i++) ((Button)_rows.Children[i]).Background = i == meant ? Inks.Of("surface-3", Ground.Over) : null;
    }

    private void Close() => (_list.IsOpen, _active, _offers) = (false, null, Array.Empty<LogOffer>());

    private void Move(int by)
    {
        _active = Meant is { } meant ? (meant + by + _offers.Count) % _offers.Count : by > 0 ? 0 : _offers.Count - 1;
        Light();
        var (top, seen) = (Air + _active.Value * Tall, _way.ViewportHeight);
        if (top < _way.VerticalOffset) _way.ChangeView(null, top - Air, null, disableAnimation: true);
        else if (top + Tall > _way.VerticalOffset + seen) _way.ChangeView(null, top + Tall + Air - seen, null, disableAnimation: true);
        FrameworkElementAutomationPeer.CreatePeerForElement(_text).RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, _offers[_active.Value].Text, "offer");
    }

    private void Take(LogOffer offer)
    {
        Put(LogQuery.Taken(_text.Text, offer));
        _active = null;
        _text.Focus(FocusState.Programmatic);
        // A tag goes on to its values.
        if (!offer.Whole) { Offer(); return; }
        Close();
        Run();
    }

    private void Key(object sender, KeyRoutedEventArgs e)
    {
        if (e.KeyStatus.IsMenuKeyDown) return;
        switch (e.Key)
        {
            case VirtualKey.Down when _offers.Count > 0: Move(1); break;
            case VirtualKey.Up when _offers.Count > 0: Move(-1); break;
            case VirtualKey.Enter or VirtualKey.Tab when Meant is { } meant: Take(_offers[meant]); break;
            case VirtualKey.Enter: Close(); Run(); break;
            // One thing after the other: the offers, the search, the field.
            case VirtualKey.Escape when _offers.Count > 0: Close(); break;
            case VirtualKey.Escape when _text.Text != "": Put(""); Run(); break;
            case VirtualKey.Escape: Left?.Invoke(); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The keys go on elsewhere.</summary>
    public Action? Left { get; set; }
}
