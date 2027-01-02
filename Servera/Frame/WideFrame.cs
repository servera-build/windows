using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Model;
using Servera.Look;
using Servera.Map;
using Servera.Pages;
using Windows.System;

namespace Servera.Frame;

/// <summary>One bar over one page. The page lies under the bar and fades out there.</summary>
internal sealed partial class WideFrame : UserControl
{
    private readonly Installation _installation;
    private readonly Route _route;
    private readonly Arguments _arguments;
    private readonly Approach _approach = new();
    /// <summary>What has the keys when another page comes: else they would go to the first button of the bar.</summary>
    private readonly UserControl _page;
    private readonly LinearGradientBrush _fade = new() { StartPoint = new(0, 0), EndPoint = new(0, 1), GradientStops = { new() { Offset = 0 }, new(), new() { Offset = 1 } } };
    private readonly Border _shade = new() { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    /// <summary>Under the title bar: the places, where that has no room for them.</summary>
    private readonly Border _line = new() { Height = BarRoom.PlacesHeight, Margin = new(8, BarRoom.Line, 8, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    private HomePlace _home;
    private int _step;

    public WideFrame(Installation installation, Route route, Arguments arguments)
    {
        (_installation, _route, _arguments) = (installation, route, arguments);
        _page = new() { Content = _approach, IsTabStop = true, UseSystemFocusVisuals = false };
        Bar = new(installation, route);
        // The bar's words change, and what is a word now must not drag or maximize the window.
        TitleBar = new() { Content = Bar, IsTabStop = false, AutoRefreshDragRegions = true };
        Content = new Grid
        {
            Background = Inks.Of("bg"),
            Children = { _page, _shade, new Border { VerticalAlignment = VerticalAlignment.Top, Child = TitleBar }, _line },
        };
        _shade.Background = _fade;
        SizeChanged += (_, e) => Fold(e.NewSize.Width);
        AddKeys();
        // Which key writes it is another one on every keyboard.
        CharacterReceived += (_, e) => { if (e.Character == '/' && !Busy) { e.Handled = true; Project?.Search(); } };
        AddHandler(PointerPressedEvent, new PointerEventHandler(Side), true);
        route.Changed += was =>
        {
            _page.Focus(FocusState.Programmatic);
            Bar.Refresh();
            _ = Show(was);
        };
        Loaded += (_, _) => _page.Focus(FocusState.Programmatic);
    }

    public Bar Bar { get; }
    public TitleBar TitleBar { get; }

    /// <summary>The project in view.</summary>
    private ProjectPage? Project => _approach.Open?.Pages.Page as ProjectPage;

    /// <summary>Its map.</summary>
    public MapView? Map => Project?.Map;

    public void Dress()
    {
        var bg = Inks.Colour("bg");
        (_fade.GradientStops[0].Color, _fade.GradientStops[1].Color, _fade.GradientStops[2].Color) = (bg, bg, Windows.UI.Color.FromArgb(0, bg.R, bg.G, bg.B));
        Bar.Places.Dress();
        foreach (var page in _approach.Pages.OfType<ProjectPage>()) page.Dress();
    }

    /// <summary>The places go under the bar, or back into it.</summary>
    private void Fold(double width)
    {
        const double fades = 28;
        var depth = BarRoom.Depth(width);
        if (_shade.Height == depth + fades) return;
        _shade.Height = depth + fades;
        _fade.GradientStops[1].Offset = (depth - 4) / (depth + fades);
        var whole = width >= BarRoom.Wide;
        if (Bar.Whole == whole) return;
        var (taken, keys) = (Bar.Places.Taken, FocusManager.GetFocusedElement(XamlRoot) as DependencyObject);
        if (whole) _line.Child = null;
        Bar.Whole = whole;
        if (!whole) (_line.Child, Bar.Places.Air) = (Bar.Places, BarRoom.Air(Bar.Places.Count, width));
        TitleBar.Height = whole ? BarRoom.Height : BarRoom.Line;
        if (taken is { } word) { UpdateLayout(); Bar.Places.Take(word); }
        // A name of the path that had the keys is another one now.
        else if (keys != null && VisualTreeHelper.GetParent(keys) == null) _page.Focus(FocusState.Programmatic);
    }

    // MARK: The page

    /// <summary>A project comes closer out of its card and goes back into it. Everywhere else one page goes and the other comes.</summary>
    /// <param name="was">Where the window was, or null when it opens.</param>
    public async Task Show(Place? was = null)
    {
        var place = _route.Place;
        var step = ++_step;
        if (_installation.Project(place.Project) is not { } project)
        {
            Stage(place.Home);
            _approach.Leave();
            return;
        }
        var view = _approach.Come(project.Id, atOnce: was == null);
        // Also when it was on its way back and is turned around.
        if (view.Pages.Page is ProjectPage there && there.Shows(project.Id, _installation.In(place)))
        {
            See(there.Open);
            there.Show(place, atOnce: false);
            return;
        }
        var open = await _installation.Open(project, _installation.In(place), _arguments.Services);
        // Someone went on before it was there.
        if (step != _step) return;
        var page = new ProjectPage(_installation, _route, open, _arguments.Scaling);
        page.Show(place, atOnce: true);
        view.Turn(page);
        See(open);
    }

    /// <summary>The bar knows all of its services now.</summary>
    private void See(OpenProject open)
    {
        if (_installation.InView == open) return;
        _installation.InView = open;
        Bar.Refresh();
    }

    /// <summary>What there is behind a project. It is made when it is looked at first, and stays as it was left.</summary>
    /// <param name="anew">With what the installation says now.</param>
    private void Stage(HomePlace home, bool anew = false)
    {
        var now = _approach.Stage.Page;
        if (now != null && _home == home && !anew) return;
        // Asked for again, the projects stay where they stood.
        var (held, taken) = _home == home && now is ProjectsPage seen ? (seen.Order, seen.Taken) : ([], null);
        // Under a project nobody sees it change.
        var fades = now != null && _home != home && _approach.Open == null;
        _approach.Turn(home == HomePlace.Projects ? new ProjectsPage(_installation, _route, held) : EmptyPage.Coming(home.ToString()), fades);
        _home = home;
        if (taken is not { } card) return;
        _approach.UpdateLayout();
        (_approach.Stage.Page as ICards)?.Take(card, seen: true);
    }

    // MARK: The ways about by hand

    private void AddKeys()
    {
        const VirtualKeyModifiers none = VirtualKeyModifiers.None, ctrl = VirtualKeyModifiers.Control, alt = VirtualKeyModifiers.Menu;
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Key(VirtualKey.Left, alt, _route.Back);
        Key(VirtualKey.Right, alt, _route.Forward);
        Key(VirtualKey.Up, alt, _route.Farther);
        Key(VirtualKey.Escape, none, () => { if (Project?.LetGo() != true) _route.Farther(); });
        Key(VirtualKey.F, ctrl, () => Project?.Search());
        Key((VirtualKey)188, ctrl, () => _route.Home(HomePlace.Settings));
        foreach (var key in new[] { (VirtualKey.F5, none), (VirtualKey.R, ctrl) }) Key(key.Item1, key.Item2, () => _ = Refresh());
        for (var i = 0; i < 9; i++)
        {
            var place = i;
            foreach (var pad in new[] { VirtualKey.Number1, VirtualKey.NumberPad1 })
            {
                Key(pad + i, ctrl, () => Bar.Places.Open(place));
                Key(pad + i, none, () => Bar.Places.Open(place));
            }
        }

        void Key(VirtualKey key, VirtualKeyModifiers with, Action then)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = with };
            accelerator.Invoked += (_, e) =>
            {
                // A key alone does nothing while someone types, or while something lies over the page.
                if (with == none && Busy) return;
                e.Handled = true;
                then();
            };
            KeyboardAccelerators.Add(accelerator);
        }
    }

    private bool Busy =>
        FocusManager.GetFocusedElement(XamlRoot) is TextBox or RichEditBox or PasswordBox || VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(one => one.Child is not ToolTip);

    /// <summary>The two buttons at the side of a mouse, wherever it is.</summary>
    private void Side(object sender, PointerRoutedEventArgs e)
    {
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind == PointerUpdateKind.XButton1Pressed) _route.Back();
        else if (kind == PointerUpdateKind.XButton2Pressed) _route.Forward();
    }

    private async Task Refresh()
    {
        await _installation.Load();
        Bar.Refresh();
        // The demo's maps do not change, and one that is looked at stays as it is.
        Stage(_home, anew: true);
        Project?.Refresh();
    }
}
