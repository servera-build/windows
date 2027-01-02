using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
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
/// Lines on a page, as wide as the window: a search over them, what is said while there are none, and the open one beside them,
/// or over them where both have no room.
/// </summary>
internal abstract partial class LinesPage : UserControl
{
    /// <summary>From here on the open line has room beside the others.</summary>
    private const double Roomy = 1000;
    private readonly DispatcherTimer _late = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Segments? _which;
    private LogSearch _search = null!;
    private LogTools _tools = null!;
    private FrameworkElement? _over;
    /// <summary>What stands in the place of the lines while there are none.</summary>
    private readonly Grid _instead = new();
    private readonly Grid _body = new() { ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } } };
    private readonly Grid _all = new() { RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto }, new() { Height = new(1, GridUnitType.Star) } } };
    private LogSide? _side;
    /// <summary>What is said instead of lines.</summary>
    private object? _says;
    private bool _taken, _shown;

    protected LinesPage(Route route)
    {
        Route = route;
        Content = _all;
        Log.Loaded += (_, _) => Take();
        SizeChanged += (_, e) => Fit(e.NewSize.Width);
        _late.Tick += (_, _) => { _late.Stop(); Bones(); };
        Unloaded += (_, _) => Leave();
    }

    /// <summary>What it is made of. It comes once, before anything is shown.</summary>
    /// <param name="item">The one service it shows. What it is asked stands beside what it writes.</param>
    /// <param name="requests">It shows what it was asked.</param>
    /// <param name="known">What the search offers.</param>
    /// <param name="over">Over the lines.</param>
    /// <param name="tools">At the end of the search.</param>
    protected void Build(CanvasService? item, bool requests, LogVocabulary? known, FrameworkElement? over, params FrameworkElement[] tools)
    {
        _over = over;
        _search = new(known, q => Set(At with { Q = q })) { Left = () => Log.Focus(FocusState.Programmatic) };
        // What was searched for there means nothing here.
        if (item is { IsAsked: true }) _which = new("Show", Ground.Page, new[] { "Output", "Requests" }, requests ? 1 : 0, one => Turn(one == 1), tight: true);
        var trail = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var one in tools) trail.Children.Add(one);
        _tools = new(_which, _search, trail);
        _body.Children.Add(Log);
        _body.Children.Add(_instead);
        Grid.SetRow(_body, 2);
        _all.Children.Add(_tools);
        _all.Children.Add(_body);
        if (over != null)
        {
            Grid.SetRow(over, 1);
            Canvas.SetZIndex(over, 1);
            _all.Children.Add(over);
        }
    }

    protected Route Route { get; }
    protected LogView Log { get; } = new();
    protected LogPlace At { get; private set; } = new();
    /// <summary>Nobody looks at it any more.</summary>
    protected bool Left { get; private set; }
    protected bool Wide => ActualWidth >= PageRoom.Wide;
    protected bool Busy { set => _search.Busy = value; }

    /// <summary>It has something to show.</summary>
    public abstract Task There { get; }

    /// <summary>All of it is read once more.</summary>
    public abstract Task Load();

    /// <summary>The other one of what a service writes and what it is asked is meant now. The route is there already.</summary>
    public Action? Turned { get; set; }

    public virtual void Dress() => Log.Dress();

    public virtual void Leave()
    {
        if (Left) return;
        Left = true;
        _late.Stop();
        _side?.Close();
        Log.Close();
    }

    // MARK: Where someone is

    /// <summary>What the way to this page asks for, or the way back to how it was. The keys are the lines' again then.</summary>
    public void Show(LogPlace at)
    {
        if (_shown && at == At) return;
        if (_shown) _taken = false;
        Change(at);
        Take();
    }

    private void Change(LogPlace at)
    {
        var was = At;
        (_shown, At, _search.Value) = (true, at, at.Q);
        Show(at, was);
    }

    protected abstract void Show(LogPlace at, LogPlace was);

    /// <summary>Someone is somewhere else on this page.</summary>
    protected void Set(LogPlace next, bool step = false)
    {
        if (Left || next == At) return;
        // The way there comes back to it.
        if (step) { Route.Go(Route.Place.Ask(next)); return; }
        Route.Settle(Route.Place.Ask(next));
        Change(next);
    }

    private void Turn(bool requests)
    {
        if (Left || At.Requests == requests) return;
        Route.Settle(Route.Place.Ask(new(Requests: requests)));
        Turned?.Invoke();
    }

    /// <summary>It comes in the place of another one. The keys stay on the switch where they turned it.</summary>
    public void Follow(LinesPage before)
    {
        if (before._which?.Keyed != true || _which == null) return;
        _taken = true;
        if (_which.IsLoaded) _which.Take(); else _which.Loaded += (_, _) => _which.Take();
    }

    // MARK: What it shows

    /// <summary>The keys are the lines' as soon as there are any, or the open one's where it lies over them, unless someone types already.</summary>
    protected void Take()
    {
        if (_taken || !IsLoaded || FocusManager.GetFocusedElement(XamlRoot) is TextBox) return;
        if (_side is { Beside: false } over) _taken = over.Take();
        else if (Log.IsLoaded && Log.Visibility == Visibility.Visible) _taken = Log.Focus(FocusState.Programmatic);
    }

    protected abstract LogLook Looks();

    /// <summary>Lines are on their way: that is said when they take a moment.</summary>
    protected void Await() { if (_instead.Children.Count == 0) _late.Start(); }

    /// <summary>What is said where there are no lines to show.</summary>
    /// <param name="says">What it depends on; it is only made when that changes.</param>
    protected void Instead(object? says, Func<EmptyPage> page)
    {
        _late.Stop();
        if (Equals(says, _says) && _instead.Children.FirstOrDefault() is not StackPanel) return;
        _says = says;
        // A button that goes away with its press leaves them to the lines.
        if (_instead.Keys() != FocusState.Unfocused) _taken = false;
        _instead.Children.Clear();
        if (says != null) _instead.Children.Add(page());
    }

    private void Bones()
    {
        if (_instead.Children.Count > 0) return;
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

    /// <summary>What is known about the open line, or nothing.</summary>
    protected abstract void Detail();

    /// <summary>Where it stands there is room for it by now.</summary>
    /// <param name="make">Beside the lines, or over them.</param>
    protected T? Side<T>(Func<bool, T> make) where T : LogSide
    {
        // How much room there is, it is told in a moment.
        if (ActualWidth < 1) return null;
        var beside = ActualWidth >= Roomy;
        if (_side is not T || _side.Beside != beside) Place(make(beside));
        return (T)_side!;
    }

    protected void NoSide() { if (_side != null) Place(null); }

    private async void Place(LogSide? next)
    {
        var keyed = _side != null && _side.Keys() != FocusState.Unfocused;
        _side?.Close();
        foreach (var room in new[] { _body, _all }) if (_side != null) room.Children.Remove(_side);
        _side = next;
        Lie(under: false);
        if (next != null)
        {
            Room();
            if (next.Beside) { Grid.SetColumn(next, 1); _body.Children.Add(next); }
            else { Grid.SetRowSpan(next, 3); Canvas.SetZIndex(next, 2); _all.Children.Add(next); }
        }
        // They go where there is something to read: over the lines nobody sees what they do there.
        if (keyed || next is { Beside: false })
        {
            _taken = false;
            _all.UpdateLayout();
            Take();
        }
        if (next == null) return;
        await Motion.To(next, "Opacity", 1, "surface", from: 0);
        if (_side != next) return;
        Lie(under: !next.Beside);
        // Who typed there cannot any more.
        Take();
    }

    /// <summary>What lies under the open line is not there for the keys either, nor for a screen reader.</summary>
    private void Lie(bool under)
    {
        foreach (var part in new FrameworkElement?[] { _tools, _over, _body }) if (part != null) part.Visibility = under ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>How much of the page the open line takes.</summary>
    private void Room()
    {
        if (_side is not { } side) return;
        (side.Width, side.Margin) = side.Beside ? (Math.Clamp(ActualWidth * 0.34, 380, 560), new Thickness(0, 0, 16, 16)) : (double.NaN, default(Thickness));
        side.Under = side.Beside ? 0 : BarRoom.Depth(ActualWidth) + 8;
    }

    // MARK: What can be done

    /// <summary>Something is done: it says so for a moment, at its foot.</summary>
    protected async void Say(string words)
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

    protected void Keep(KeptLines next)
    {
        Kept.Keep(all => all with { Lines = next });
        Log.Look = Looks();
    }

    // MARK: What there is room for

    protected virtual void Fit(double width)
    {
        var wide = width >= PageRoom.Wide;
        (_tools.Wide, _tools.Margin) = (wide, new(20, BarRoom.Depth(width) + (wide ? 0 : 10), 20, 0));
        if (_over != null) _over.Margin = new(20, wide ? 20 : 14, 20, wide ? 16 : 4); else _body.Margin = new(0, wide ? 12 : 8, 0, 0);
        Log.Look = Looks();
        Room();
        Detail();
    }

    // MARK: The keys

    public void Search()
    {
        // Over the lines nobody sees it.
        if (_side is { Beside: false }) Set(At with { Line = null, Request = null });
        _search.Take();
    }

    /// <summary>What is marked, or begun, is let go before the page is left, and then the open line is closed.</summary>
    /// <returns>Whether there was any of it.</returns>
    public virtual bool LetGo()
    {
        if (Log.Unmark()) return true;
        if (At is { Line: null, Request: null }) return false;
        Set(At with { Line = null, Request = null });
        Log.Focus(FocusState.Programmatic);
        return true;
    }
}
