using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Servera.Core;
using Servera.Core.Frame;
using Servera.Core.Model;
using Servera.Look;
using Servera.Map;
using Windows.Foundation;

namespace Servera.Frame;

/// <summary>
/// The bar: on the left where one is, a path whose names lead back or change over; in the middle the places of what is open,
/// as words; on the right the same few things everywhere. It has no ground: the page fades out under it.
/// </summary>
internal sealed partial class Bar : Panel
{
    private const double Line = BarRoom.Line;
    private const double Edge = 8;

    private readonly Installation _installation;
    private readonly Route _route;
    private readonly PathRow _path = new();
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly StateControl _state;
    private readonly PersonMenu _person;
    private (double Path, double Start, double Places) _fit;

    public Bar(Installation installation, Route route)
    {
        (_installation, _route) = (installation, route);
        Places = new(route);
        _state = new(installation, route);
        _person = new(installation, route);
        // Search and Add have their room; they come with their pages.
        foreach (var (icon, name) in new[] { (Icons.Search, "Search"), (Icons.Plus, "New Project") })
        {
            var button = Parts.Quiet(new Grid { Width = 36, Children = { Icons.Drawn(icon, 18, Inks.Of("fg-muted")) } }, name);
            button.IsEnabled = false;
            _actions.Children.Add(button);
        }
        _actions.Children.Add(_state);
        _actions.Children.Add(_person);
        Children.Add(_path);
        Children.Add(Places);
        Children.Add(_actions);
    }

    /// <summary>They are in the bar, or in a line of their own under it.</summary>
    public PlaceWords Places { get; }

    /// <summary>The places are in it. In a narrow window it lets them go.</summary>
    public bool Whole
    {
        get;
        set
        {
            field = value;
            // What comes first in the bar comes first for the keys.
            if (value) Children.Insert(1, Places); else Children.Remove(Places);
            Names();
        }
    } = true;

    /// <summary>Says anew where the window is.</summary>
    public void Refresh()
    {
        Places.Refresh(_installation.Service(_route.Place));
        _state.Refresh();
        _person.Refresh();
        Names();
    }

    private void Names()
    {
        _path.Clear();
        _path.Add(Home(), when: _route.Place.Service == null ? Shown.Always : Shown.Roomy);
        if (_installation.Project(_route.Place.Project) is { } project) NamesIn(project);
        else _path.Add(new PathLabel(Workspace), Turn.Last);
        // A path that was cut and still is takes as much room as before, and would not be asked again what it wants.
        InvalidateMeasure();
    }

    /// <summary>Someone alone in the only workspace sees the product's name.</summary>
    private string Workspace => _installation.Me?.Workspaces is { Count: > 1 } several ? several[0].Name : "Servera";

    private Button Home()
    {
        var mark = Parts.Quiet(new Grid { Width = 36, Children = { Icons.Mark(20, Inks.Of("fg")) } }, "All projects", "All Projects");
        mark.Click += (_, _) => _route.Home();
        return mark;
    }

    private void NamesIn(ProjectSummary project)
    {
        var place = _route.Place;
        EnvironmentSummary[] environments = [.. project.Environments ?? []];
        var several = environments.Length > 1;
        var here = environments.FirstOrDefault(one => one.Id == place.Environment) ?? environments.FirstOrDefault();
        var projects = _installation.Projects.ByUse().Select(one => (Says(one), one.Id == project.Id, (Action)(() => _route.Open(one.Id, _route.Place.ProjectPlace))));
        var beside = environments.Select(one => (one.Name, one == here, (Action)(() => _route.Go(_route.Place with { Environment = one.Id }))));
        if (place.Service is { } open) { NamesOf(open); return; }
        if (several && !Whole)
        {
            // In a narrow window the project's menu has the environments too. Under its name stands the one in view, unless it is the usual one.
            var under = here == environments[0] ? null : here!.Name;
            _path.Add(Menu(new(project.Name, menu: true, beside: true, under), under == null ? $"Project: {project.Name}" : $"Project: {project.Name}, {under}", "Project", beside, projects), Turn.Last);
            return;
        }
        _path.Add(Menu(new(project.Name, menu: true, several), $"Project: {project.Name}", "Project", projects), several ? Turn.First : Turn.Last, several ? PathPart.Known(project.Name, 112) : 0);
        if (!several) return;
        _path.Add(Step());
        _path.Add(Menu(new(here!.Name, menu: true, several), $"Environment: {here.Name}", "Environment", beside), Turn.Last);

        // Closer, the names before it lead back. Where there is little room an arrow stands for them, and an environment that is not
        // the usual one under the service's name.
        void NamesOf(Guid id)
        {
            var back = Parts.Quiet(new Grid { Width = 36, Children = { Icons.Drawn(Icons.ChevronLeft, 22, Inks.Of("fg")) } }, "Back", $"Back to {(place.Deployment != null ? "all deployments" : project.Name)}");
            back.Click += (_, _) => _route.Farther();
            _path.Add(back, when: Shown.Tight);
            var name = Parts.Quiet(new PathLabel(project.Name) { Leads = true }, project.Name, "Project");
            name.Click += (_, _) => _route.Go(_route.Place.LeaveService());
            _path.Add(name, Turn.First, PathPart.Known(project.Name, 80), Shown.Roomy);
            if (several)
            {
                _path.Add(Step(), when: Shown.Long);
                _path.Add(Menu(new(here!.Name, menu: true) { Leads = true }, $"Environment: {here.Name}", "Environment", beside), Turn.Next, 80, Shown.Long);
            }
            var services = _installation.Services(place);
            if (services.FirstOrDefault(one => one.Id == id) is not { } service) return;
            _path.Add(Step(), when: Shown.Roomy);
            var under = several && here != environments[0] ? here!.Name : null;
            PathLabel label = new(service.Name, menu: services.Count > 1, under: under, image: Marks.Shown(service.Mark, 20)) { UnderWhenBrief = true };
            var neighbours = services.OrderBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase).Select(one => (one.Said, one.Id == id, (Action)(() => _route.OpenService(one.Id, _route.Place.ServicePlace))));
            // Alone in its project it is only its name.
            _path.Add(services.Count > 1 ? Menu(label, under == null ? $"Service: {service.Name}" : $"Service: {service.Name}, {under}", "Service", neighbours) : label, Turn.Last);
        }

        static TextBlock Step() => Text.Say("/", "lead", "fg-subtle").InBar();

        // Only what is not as it should be needs words.
        static string Says(ProjectSummary one) => ProjectNote.Of(one) is { Tone: Tone.Danger or Tone.Warning } note ? $"{one.Name} – {note.Whole}" : one.Name;
    }

    /// <summary>A name with its neighbours behind it.</summary>
    private static Button Menu(PathLabel label, string name, string hint, params IEnumerable<(string Name, bool Here, Action Open)>[] parts)
    {
        var button = Parts.Quiet(label, name, hint);
        var menu = Parts.Menu();
        foreach (var part in parts)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            foreach (var (one, here, open) in part) menu.Items.Add(Parts.Check(one, here, open));
        }
        button.Flyout = menu;
        return button;
    }

    // MARK: The room

    // Everything is measured here and only placed below: what is measured again while it is placed is laid out without end.
    protected override Size MeasureOverride(Size available)
    {
        var window = XamlRoot.Size.Width;
        var width = Math.Min(available.Width, window);
        _state.Tight = _path.Tight = window < BarRoom.Roomy;
        if (Whole) Places.Air = BarRoom.Air(Places.Count, window);
        foreach (var child in Children) { if (child != _path) child.Measure(new(double.PositiveInfinity, Line)); }
        var others = _actions.DesiredSize.Width + window - width;
        // Three names in less than this would each be a few letters.
        _path.Brief = _path.Tight || window - 2 * Edge - others - Places.DesiredSize.Width - 2 * BarRoom.Gap < 480;
        _path.Measure(new(double.PositiveInfinity, Line));
        // The places stand in the middle of the window, not of what its buttons leave.
        _fit = BarRoom.Fit(window - 2 * Edge, _path.DesiredSize.Width, Whole ? Places.DesiredSize.Width : 0, others);
        _path.Measure(new(_fit.Path, Line));
        if (Whole) Places.Measure(new(_fit.Places, Line));
        // The line under it begins where it ends: what is in the title bar drags the window.
        return new(width, Whole ? BarRoom.Height : Line);
    }

    protected override Size ArrangeOverride(Size size)
    {
        Put(_path, Edge, _fit.Path);
        if (Whole) Put(Places, Edge + _fit.Start, _fit.Places);
        Put(_actions, size.Width - Edge - _actions.DesiredSize.Width, _actions.DesiredSize.Width);
        return size;

        static void Put(UIElement part, double x, double width) => part.Arrange(new(x, (Line - part.DesiredSize.Height) / 2, width, part.DesiredSize.Height));
    }
}

/// <summary>A name in the path. One with a menu says so.</summary>
internal sealed partial class PathLabel : Panel
{
    private const double Tall = 36, Arrow = 14, Gap = 6;
    private readonly bool _beside;
    private const double Picture = 20;
    private readonly StackPanel _words = new();
    private readonly TextBlock _name;
    private readonly TextBlock? _under;
    private readonly FrameworkElement? _arrow, _image;

    /// <param name="beside">There is another such name: where there is little room, neither has an arrow.</param>
    /// <param name="under">In small words below it.</param>
    /// <param name="image">What it is, before the name.</param>
    public PathLabel(string text, bool menu = false, bool beside = false, string? under = null, FrameworkElement? image = null)
    {
        _beside = beside;
        _words.Children.Add(_name = Text.Say(text, "lead", weight: FontWeights.SemiBold).InBar());
        if (under != null) _words.Children.Add(_under = Text.Say(under, "micro", "fg-muted").InBar());
        if (image != null) Children.Add(_image = image);
        Children.Add(_words);
        if (menu) Children.Add(_arrow = Icons.Drawn(Icons.ChevronDown, Arrow, Inks.Of("fg-subtle")));
    }

    /// <summary>With little room the arrow goes before the name does.</summary>
    public bool Tight { get; set { if (field != value) { field = value; InvalidateMeasure(); } } }

    /// <summary>Something in it is open, whose name comes after it: it is quiet, and leads back.</summary>
    public bool Leads { init { if (value) (_name.FontWeight, _name.Foreground) = (FontWeights.Normal, Inks.Of("fg-muted")); } }

    /// <summary>What is below it has a place of its own in the path, as long as there is room for that.</summary>
    public bool UnderWhenBrief { get; init { field = value; Brief = false; } }

    public bool Brief { set { if (UnderWhenBrief && _under != null) _under.Visibility = value ? Visibility.Visible : Visibility.Collapsed; } }

    private double Side => Tight ? 6 : 10;
    private double Before => Side + (_image == null ? 0 : Picture + Gap);
    private double After => _arrow is { Opacity: > 0 } ? Gap + Arrow : 0;

    protected override Size MeasureOverride(Size available)
    {
        _words.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
        _image?.Measure(new(Picture, Picture));
        // At 125% each of these is rounded by itself, and a name that lacks a hair is cut by a whole letter.
        var words = Before + Math.Ceiling(_words.DesiredSize.Width) + 1 + Side;
        if (_arrow != null) _arrow.Opacity = Tight && (_beside || words + Gap + Arrow > available.Width) ? 0 : 1;
        _arrow?.Measure(new(Arrow, Tall));
        var width = Math.Min(available.Width, words + After);
        _words.Measure(new(Math.Max(0, width - Before - Side - After), double.PositiveInfinity));
        return new(width, Math.Max(Tall, _words.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        _image?.Arrange(new(Side, (size.Height - Picture) / 2, Picture, Picture));
        _words.Arrange(new(Before, (size.Height - _words.DesiredSize.Height) / 2, Math.Max(0, size.Width - Before - Side - After), _words.DesiredSize.Height));
        _arrow?.Arrange(new(size.Width - Side - Arrow, 0, Arrow, size.Height));
        return size;
    }
}

/// <summary>When a part of the path is there: where it says less, where it has room for its names, or only where it has room for all of them.</summary>
internal enum Shown { Always, Tight, Roomy, Long }

/// <summary>The names of the path beside each other. Where they have less room than they want, one after the other gives way.</summary>
internal sealed partial class PathRow : Panel
{
    private const double Gap = 2;
    private readonly List<(Turn Turn, double Keeps, Shown When)> _ways = [];

    public bool Tight { get; set { if (field != value) { field = value; Dress(); } } }

    /// <summary>Not even with less in it than usual there is room for all of its names.</summary>
    public bool Brief { get; set { if (field != value) { field = value; Dress(); } } }

    public void Add(UIElement part, Turn turn = Turn.Never, double keeps = 0, Shown when = Shown.Always)
    {
        _ways.Add((turn, keeps, when));
        Children.Add(part);
        Dress(part, when);
    }

    public void Clear()
    {
        _ways.Clear();
        Children.Clear();
    }

    private void Dress() { for (var i = 0; i < Children.Count; i++) Dress(Children[i], _ways[i].When); }

    private void Dress(UIElement part, Shown when)
    {
        part.Visibility = when switch { Shown.Tight => Tight, Shown.Roomy => !Tight, Shown.Long => !Brief, _ => true } ? Visibility.Visible : Visibility.Collapsed;
        if ((part as PathLabel ?? (part as ContentControl)?.Content as PathLabel) is { } name) (name.Tight, name.Brief) = (Tight, Brief);
    }

    private double Gaps => Gap * Math.Max(0, Children.Count(child => child.Visibility == Visibility.Visible) - 1);

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(new(double.PositiveInfinity, available.Height));
        var gaps = Gaps;
        // Sizes are rounded to the screen's points on their way, and a name must not be cut for that.
        var widths = PathPart.Share(available.Width - gaps + 1, Children.Select((child, i) => new PathPart(child.DesiredSize.Width, _ways[i].Turn, _ways[i].Keeps)).ToArray());
        for (var i = 0; i < widths.Length; i++) { if (widths[i] < Children[i].DesiredSize.Width) Children[i].Measure(new(widths[i], available.Height)); }
        return new(Children.Sum(child => child.DesiredSize.Width) + gaps, Children.Select(child => child.DesiredSize.Height).DefaultIfEmpty().Max());
    }

    protected override Size ArrangeOverride(Size size)
    {
        double x = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            // Of the gap a hair is the name's: at 125% its room is rounded, and it would be cut.
            child.Arrange(new(x, (size.Height - child.DesiredSize.Height) / 2, child.DesiredSize.Width + 1, child.DesiredSize.Height));
            x += child.DesiredSize.Width + Gap;
        }
        return size;
    }
}
