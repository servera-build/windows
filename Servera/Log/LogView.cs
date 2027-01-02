using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Servera.Core;
using Servera.Core.Log;
using Servera.Look;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace Servera.Log;

/// <summary>
/// Lines of a log: the clock time, what was said, a red bar beside an error and nothing else coloured. It stays at the newest line
/// until someone reads further up, or opens one; then a way back stands at its foot. Only the lines in sight are drawn, so
/// thousands of them are no trouble.
/// </summary>
internal sealed partial class LogView : UserControl
{
    /// <summary>Under the last line, and how close to it is still at the end.</summary>
    private const double Foot = 12, AtEnd = 24;
    /// <summary>How close to its first or last line someone comes before more is read.</summary>
    private const double Near = 1500;
    /// <summary>How far apart the two presses of a double click may be.</summary>
    private const double Twice = 4;
    private readonly LogPen _pen = new();
    private readonly LogLayout _layout;
    private readonly CanvasVirtualControl _canvas = new();
    private readonly ScrollViewer _way;
    private readonly Border _edge = new() { Height = 12, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly Button _newest;
    private readonly TextBlock _note = Text.Say("", "caption", "fg-muted", Microsoft.UI.Text.FontWeights.Medium, Ground.Over);
    private readonly Border _said;
    /// <summary>What stands at its foot, over the lines.</summary>
    private readonly StackPanel _foot;
    private readonly Letters _ground;
    private readonly DispatcherTimer _further = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private IReadOnlyList<LogLine> _lines = Array.Empty<LogLine>();
    private IReadOnlyList<string> _words = Array.Empty<string>();
    /// <summary>It has shown lines, and the one it was to begin at.</summary>
    private bool _began;
    private long? _start;
    /// <summary>It goes on to every new line.</summary>
    private bool _follows = true;
    /// <summary>The open line was opened at the end: closing it goes back there.</summary>
    private bool _resumes;
    /// <summary>What was said last of whether someone reads.</summary>
    private bool? _reading;
    /// <summary>The first line of the message the pointer is on, and where in the list the pointer is.</summary>
    private long? _hovered;
    private double? _over;
    /// <summary>When and where a press opened something last: the second one of a double click does not close it again.</summary>
    private (long When, Point Where) _pressed;
    /// <summary>How far down it is, or is going to be with the next frame.</summary>
    private double _at;
    /// <summary>How long it was and how much of it could be seen, when it last moved.</summary>
    private (double Long, double Seen) _room;
    /// <summary>It gets another height with the next layout, and goes there then.</summary>
    private bool _grows;
    private double? _then;
    /// <summary>The line it glides to.</summary>
    private long? _aim;
    private (LogSpot From, LogSpot To)? _marked;
    /// <summary>Where the pointer was pressed, and where on the page it is now.</summary>
    private (LogSpot Spot, Point At)? _press;
    private Point _pointer;
    /// <summary>The line that opens when it is let go there.</summary>
    private long? _meant;

    public LogView()
    {
        _layout = new(_pen.Rows);
        _way = new() { Content = _ground = new(_canvas), HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsTabStop = false };
        _newest = NewestButton();
        _said = Floats(Parts.Dot(Tone.Warning), _note, 16);
        _said.Visibility = Visibility.Collapsed;
        _foot = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(0, 0, 20, 24), Children = { _said, _newest } };
        Content = new Grid { Children = { _way, _edge, _foot } };
        (IsTabStop, UseSystemFocusVisuals, FocusVisualMargin) = (true, true, new(4));
        this.Named("Log");
        _canvas.RegionsInvalidated += Draw;
        _way.ViewChanged += (_, e) =>
        {
            if (!e.IsIntermediate) _aim = null;
            if (!_grows) Moved(_way.VerticalOffset);
        };
        _way.SizeChanged += (_, _) => Lay();
        _canvas.SizeChanged += Grown;
        _further.Tick += (_, _) => Drag();
        ContextRequested += Ask;
        // What is pressed at the foot is not the line under it.
        _foot.PointerPressed += (_, e) => e.Handled = true;
        _foot.Tapped += (_, e) => e.Handled = true;
        Unloaded += (_, _) => _further.Stop();
        Dress();
    }

    /// <summary>Nobody reads it any more. Its canvas and whoever listens to it hold each other, and would stay for good.</summary>
    public void Close()
    {
        if (_way.Content == null) return;
        _further.Stop();
        _way.Content = null;
        _canvas.RegionsInvalidated -= Draw;
        _canvas.SizeChanged -= Grown;
        _canvas.RemoveFromVisualTree();
    }

    /// <summary>How its lines are drawn. How large they are and how wide, it knows itself.</summary>
    public LogLook Look
    {
        get;
        set
        {
            if (value.Same(field)) return;
            field = value;
            _foot.Margin = new(0, 0, Math.Max(20, value.Inset), value.Stacks ? 12 : 24);
            Lay();
        }
    } = new();

    /// <summary>What a press on a line does: it gives the first line of its message, or nothing where that is the open one.</summary>
    public Action<long?>? Opens { get; set { field = value; _ground.Reads(value == null); } }

    /// <summary>More is read when someone comes close to the first line, or to the last.</summary>
    public Action? Older { get; set; }
    public Action? Newer { get; set; }
    /// <summary>The newest line is not among these: this leads there.</summary>
    public Action? Newest { get; set; }
    /// <summary>Whether someone reads what is there, or it goes on to every new line.</summary>
    public Action<bool>? Reading { get; set; }

    /// <summary>There is more before its lines, and after them.</summary>
    public (bool Older, bool Newer) More { get; set; }

    /// <summary>What is wrong with it while it shows: a server that has stopped answering.</summary>
    public string? Note
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _said.Visibility = value == null ? Visibility.Collapsed : Visibility.Visible;
            if (value == null) return;
            _note.Text = value;
            _ = Motion.To(_said, "Opacity", 1, "surface", from: 0);
        }
    }

    /// <summary>The line that is open. All of its message is lit.</summary>
    public long? Open
    {
        get;
        set
        {
            if (field == value) return;
            var was = field;
            field = value;
            // One that is opened stays where it is, whatever comes.
            if (was == null && _began) (_resumes, _follows) = (_follows, false);
            Light(was);
            Light(value);
            if (!_began) return;
            if (value is { } line) See(line);
            else if (_resumes) Follow(glides: false);
            else Tell();
        }
    }

    /// <summary>Other lines than before: they begin at their newest, or at one of them.</summary>
    public void Begin(long? start = null)
    {
        (_began, _start, _follows, _resumes, _reading, _hovered) = (false, start, true, false, null, null);
        Mark(null);
    }

    /// <param name="words">What was searched for: it is marked wherever it stands.</param>
    public void Say(IReadOnlyList<LogLine> lines, params IReadOnlyList<string> words)
    {
        (_lines, _words) = (lines, words);
        Lay();
    }

    /// <summary>Brings a line to the top, and stays there while others come.</summary>
    public void Go(long line)
    {
        if (_layout.Place(line) is not { } place) return;
        _follows = false;
        if (To(_layout.Items[place].Y - Foot, glides: true)) _aim = line;
    }

    /// <returns>Whether something was marked, and is not any more.</returns>
    public bool Unmark()
    {
        if (_marked == null) return false;
        Mark(null);
        return true;
    }

    // MARK: Where it is

    private double End => Math.Max(0, _canvas.Height - _way.ActualHeight);

    private void Lay()
    {
        if (_way.ActualWidth < 1 || _way.ActualHeight < 1 || _way.Content == null) return;
        // What is read stays where it is: the open line, or else the first one in sight. What it glides to is still where it glides.
        var open = Open is { } line && _layout.Place(line) is { } there && _layout.Items[there] is var one && one.Y < _at + _way.ActualHeight && one.Bottom > _at ? there : (int?)null;
        var read = _follows || !_began ? null : (_aim is { } aim ? _layout.Place(aim) : open ?? _layout.At(_at + 24)) is { } first ? _layout.Items[first] : null;
        var above = read == null ? 0 : _aim == null ? _layout.RowsY(read) - _at : Foot;
        var was = read == null ? 0 : _layout.RowsY(read);
        _layout.Lay(_lines, Look with { Width = _way.ActualWidth, Letter = _pen.Letter, Row = _pen.Row });
        var height = Math.Max(_way.ActualHeight, _layout.Height + Foot);
        // It may have been about to get another one, and does not now.
        _grows = Math.Abs(_canvas.ActualHeight - height) >= 1;
        _canvas.Height = height;
        _canvas.Invalidate();
        if (!_began && _layout.Items.Count > 0)
        {
            _began = true;
            if ((_start ?? Open) is { } start && _layout.Place(start) != null) { _follows = false; Centre(_layout.Message(start)); }
        }
        if (_follows) To(End);
        // Lines that come at the end move nothing.
        else if (read != null && _layout.Items.Count > 0)
        {
            // One that was let go leaves its neighbour in its place.
            var now = _layout.Items[_layout.Place(read.Line.Id) ?? 0];
            if (_aim == null ? _layout.RowsY(now) != was : now.Y != read.Y) To(_aim == null ? _layout.RowsY(now) - above : now.Y - above);
        }
        if (!_grows && _then is { } then) To(then);
        Hover();
        Tell();
    }

    /// <summary>Where the lines of a message begin and end.</summary>
    private (double Top, double Bottom) Span(IReadOnlyList<int> message) => (LogLayout.LineY(_layout.Items[message[0]]), _layout.Items[message[^1]].Bottom);

    /// <summary>Puts a message in the middle, or its beginning near the top where it is longer than the list.</summary>
    private void Centre(IReadOnlyList<int> message)
    {
        var (top, bottom) = Span(message);
        To(top - Math.Max(40, (_way.ActualHeight - Foot - (bottom - top)) / 2));
    }

    /// <summary>
    /// Brings the open message into sight: in its middle where it was out of it, and only as far as it has to where a part of it
    /// was there.
    /// </summary>
    private void See(long line)
    {
        if (_layout.Message(line) is not { Count: > 0 } message) return;
        var (top, bottom) = Span(message);
        var (from, until) = (_at + 40, _at + _way.ActualHeight - Foot - 24);
        if (top > _at + _way.ActualHeight || bottom < _at) Centre(message);
        else if (bottom - top > until - from) { if (top > until - 60) To(top - 40); }
        else if (top < from) To(top - 40);
        else if (bottom > until) To(bottom + 24 + Foot - _way.ActualHeight);
        Tell();
    }

    /// <summary>Only now there is as far to go as it is long.</summary>
    private void Grown(object sender, SizeChangedEventArgs e)
    {
        // It is told of another width before that.
        if (!_grows || Math.Abs(_canvas.ActualHeight - _canvas.Height) >= 1) return;
        _grows = false;
        // Where it was on its way to, or where it is by now: what it said of that meanwhile was not heard.
        if (_then is { } then) To(then); else Moved(_way.VerticalOffset);
    }

    /// <returns>Whether it is on its way there. It says itself where it is then.</returns>
    private bool To(double y, bool glides = false)
    {
        y = Math.Clamp(y, 0, End);
        glides &= Motion.On && !_grows;
        (_aim, _then) = (null, _grows ? y : null);
        if (!_grows) _way.ChangeView(null, y, null, disableAnimation: !glides);
        if (!glides) _at = y;
        return glides;
    }

    private void Moved(double at)
    {
        var (was, room) = (_at, (_canvas.Height, _way.ActualHeight));
        var fits = room != _room;
        (_at, _room) = (at, room);
        // Someone reads further up, or came back to the end. In a window of another size it is moved without anybody, and on its
        // way to a line it only comes past.
        if (_aim != null) { }
        // Where newer ones are not here yet it is no end, but the newest may be on their way.
        else if (at >= End - AtEnd) { if (!More.Newer) _follows = !_resumes; }
        else if (fits && _follows) DispatcherQueue.TryEnqueue(() => { if (_follows) To(End); });
        else if (at < was) (_follows, _resumes) = (false, false);
        // The pointer may stand still while the lines move under it.
        Hover();
        Tell();
    }

    /// <summary>What follows from where it is now: a way to the newest line, and more to read.</summary>
    private void Tell()
    {
        if (!_began) return;
        var below = End - _at;
        var away = below > AtEnd || More.Newer ? Visibility.Visible : Visibility.Collapsed;
        if (_newest.Visibility != away)
        {
            _newest.Visibility = away;
            if (away == Visibility.Visible) _ = Motion.To(_newest, "Opacity", 1, "surface", from: 0);
        }
        if (_reading != !_follows) Reading?.Invoke((_reading = !_follows).Value);
        if (More.Older && _at < Near) Older?.Invoke();
        if (More.Newer && below < Near) Newer?.Invoke();
    }

    /// <summary>To the newest line, and on with the ones that come.</summary>
    private void Follow(bool glides = true)
    {
        // Before they are asked for: the list goes to its end as soon as they are here.
        (_follows, _resumes) = (true, false);
        if (More.Newer) Newest?.Invoke();
        To(End, glides && End - _at < 2 * _way.ActualHeight);
        Tell();
    }

    private Button NewestButton()
    {
        var word = Text.Say("Newest", "caption", weight: Microsoft.UI.Text.FontWeights.Medium);
        var button = Parts.Quiet(Floats(Icons.Drawn(Icons.ArrowDown, 16, Inks.Of("fg")), word, 12), "Newest");
        button.Visibility = Visibility.Collapsed;
        // It goes away with its press, and the keys stay with the lines.
        button.Click += (_, _) => { Focus(FocusState.Programmatic); Follow(); };
        return button;
    }

    private static Border Floats(FrameworkElement sign, TextBlock word, double before)
    {
        var both = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(before, 0, 16, 0), Children = { sign, word } };
        return new() { Height = 36, CornerRadius = new(18), Background = Inks.Of("surface", Ground.Over), BorderBrush = Inks.Of("border-strong"), BorderThickness = new(1), Child = both };
    }

    // MARK: Drawing

    /// <summary>The lines go under the top edge as if they faded out there, into the page's ground, light or dark.</summary>
    public void Dress()
    {
        var bg = Inks.Colour("bg");
        _edge.Background = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1), GradientStops = { new() { Color = bg }, new() { Color = Windows.UI.Color.FromArgb(0, bg.R, bg.G, bg.B), Offset = 1 } } };
        _canvas.Invalidate();
    }

    private void Draw(CanvasVirtualControl canvas, CanvasRegionsInvalidatedEventArgs e)
    {
        var marked = Marked;
        var lit = new HashSet<int>([.. _layout.Message(_hovered), .. _layout.Message(Open)]);
        foreach (var region in e.InvalidatedRegions)
        {
            using var to = canvas.CreateDrawingSession(region);
            to.TextAntialiasing = Microsoft.Graphics.Canvas.Text.CanvasTextAntialiasing.Grayscale;
            for (var i = _layout.At(region.Top) ?? int.MaxValue; i < _layout.Items.Count && _layout.Items[i].Y < region.Bottom; i++)
            {
                var item = _layout.Items[i];
                _pen.Write(to, _layout, item, (region.Top, region.Bottom), _words, lit.Contains(i), LogLayout.Marked(marked, i, item.Text.Length));
            }
        }
    }

    // MARK: Opening

    /// <summary>A message is lit now, or not any more.</summary>
    private void Light(long? line)
    {
        if (_layout.Message(line) is not { Count: > 0 } message) return;
        var (top, bottom) = Span(message);
        (top, bottom) = (Math.Max(0, top), Math.Min(_canvas.ActualHeight, bottom));
        // While it gets another height all of it is drawn anyway.
        if (!_grows && bottom > top) _canvas.Invalidate(new Rect(0, top, _canvas.ActualWidth, bottom - top));
    }

    private void Hover(PointerRoutedEventArgs e)
    {
        _over = e.GetCurrentPoint(_way).Position.Y;
        Hover();
    }

    private void Hover()
    {
        var y = _over + _at;
        var now = Opens != null && y >= 0 && y < _layout.Height && _layout.At(y.Value) is { } place ? _layout.Items[_layout.Message(_layout.Items[place].Line.Id)[0]].Line.Id : (long?)null;
        if (now == _hovered) return;
        var was = _hovered;
        _hovered = now;
        Light(was);
        Light(now);
    }

    /// <summary>Any line of a message opens it, and one of the open message closes it.</summary>
    internal void Press(long line)
    {
        if (Opens is not { } opens || _layout.Message(line) is not { Count: > 0 } message) return;
        opens(Open is { } open && _layout.Place(open) is { } place && message.Contains(place) ? null : _layout.Items[message[0]].Line.Id);
    }

    /// <summary>The message before the open one, or after it. Without one, the last in sight.</summary>
    private void Step(int by)
    {
        if (_layout.Items.Count == 0) return;
        int next;
        if (_layout.Message(Open) is { Count: > 0 } message)
        {
            next = message[0];
            do next += by; while (next >= 0 && next < _layout.Items.Count && !_layout.Begins(next));
            if (next < 0 || next >= _layout.Items.Count) return;
        }
        else if (_layout.At(_at + _way.ActualHeight - Foot - 8) is { } last) next = _layout.Message(_layout.Items[last].Line.Id)[0];
        else return;
        var line = _layout.Items[next].Line;
        Opens?.Invoke(line.Id);
        // The keys stay with the list, so nobody else says which one it is.
        if (FocusState != FocusState.Unfocused) FrameworkElementAutomationPeer.CreatePeerForElement(this).RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, line.Spoken, "line");
    }

    // MARK: Marking

    private ((int Place, int At) From, (int Place, int At) To)? Marked => _marked is var (from, to) ? _layout.Marked(from, to) : null;

    private void Mark((LogSpot From, LogSpot To)? marked)
    {
        if (_marked == marked) return;
        _marked = marked;
        _canvas.Invalidate();
    }

    private LogSpot? Spot(Point at) => _layout.Spot(at.X, at.Y, _pen.Closest);

    protected override void OnPointerPressed(PointerRoutedEventArgs e)
    {
        var now = e.GetCurrentPoint(_canvas);
        // A finger moves the lines.
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch || !now.Properties.IsLeftButtonPressed) return;
        Focus(FocusState.Pointer);
        e.Handled = true;
        Hover(e);
        if (Spot(now.Position) is not { } spot) return;
        var further = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) && _marked != null;
        if (further) Mark(_marked!.Value with { To = spot }); else Mark(null);
        _press = (_marked?.From ?? spot, now.Position);
        _meant = !further && now.Position.Y < _layout.Height ? spot.Line : null;
        CapturePointer(e.Pointer);
    }

    /// <summary>A finger that moves nothing means the line.</summary>
    protected override void OnTapped(TappedRoutedEventArgs e)
    {
        if (e.PointerDeviceType == PointerDeviceType.Touch && e.GetPosition(_canvas) is var at && at.Y < _layout.Height && Spot(at) is { } spot) Press(spot.Line);
    }

    protected override void OnPointerMoved(PointerRoutedEventArgs e)
    {
        if (_press is not { } press)
        {
            if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) Hover(e);
            return;
        }
        var at = e.GetCurrentPoint(_canvas).Position;
        if (_marked == null && Math.Abs(at.X - press.At.X) + Math.Abs(at.Y - press.At.Y) <= 3) return;
        // Who marks a part of a line does not want it opened.
        _meant = null;
        _pointer = e.GetCurrentPoint(_way).Position;
        _further.Start();
        if (Spot(at) is { } spot) Mark((press.Spot, spot));
    }

    /// <summary>Held above the first line in sight or below the last one, it goes on in that way.</summary>
    private void Drag()
    {
        var past = _pointer.Y < 0 ? _pointer.Y : Math.Max(0, _pointer.Y - _way.ActualHeight);
        if (_press is not { } press || past == 0) { _further.Stop(); return; }
        if (past < 0) _follows = false;
        To(_at + past / 3);
        if (Spot(new(_pointer.X, _at + _pointer.Y)) is { } spot) Mark((press.Spot, spot));
    }

    protected override void OnPointerReleased(PointerRoutedEventArgs e)
    {
        var line = _press == null ? null : _meant;
        if (_press != null) Hover(e);
        ReleasePointerCapture(e.Pointer);
        if (line == null) return;
        // By its place and not by its line: the first press may have moved the list.
        var (now, at, was) = (Environment.TickCount64, e.GetCurrentPoint(this).Position, _pressed);
        _pressed = (now, at);
        if (now - was.When >= new Windows.UI.ViewManagement.UISettings().DoubleClickTime || Math.Abs(at.X - was.Where.X) > Twice || Math.Abs(at.Y - was.Where.Y) > Twice) Press(line.Value);
    }

    protected override void OnPointerCaptureLost(PointerRoutedEventArgs e)
    {
        (_press, _meant) = (null, null);
        _further.Stop();
    }

    protected override void OnPointerExited(PointerRoutedEventArgs e)
    {
        _over = null;
        Hover();
    }

    private void All()
    {
        if (_layout.Items is not [var first, ..] || _layout.Items is not [.., var last]) return;
        Mark((new(first.Line.Id, 0), new(last.Line.Id, last.Text.Length)));
    }

    /// <param name="line">Its message is meant where nothing is marked.</param>
    private void Copy(long? line)
    {
        if (Marked is { } marked) Parts.Take(_layout.Text(marked));
        else if (_layout.Message(line) is { Count: > 0 } message) Parts.Take(_layout.Text(message));
    }

    private void Ask(UIElement sender, ContextRequestedEventArgs e)
    {
        if (_layout.Items.Count == 0) return;
        e.Handled = true;
        var menu = Parts.Menu();
        var byHand = e.TryGetPosition(_canvas, out var at);
        var line = byHand ? Spot(at)?.Line : Open;
        if (line != null || Marked != null) menu.Items.Add(Parts.Item("Copy", () => Copy(line), "Ctrl+C"));
        menu.Items.Add(Parts.Item("Select All", All, "Ctrl+A"));
        menu.ShowAt(byHand ? _canvas : this, new FlyoutShowOptions { Position = byHand ? at : new(Look.Inset, 24) });
    }

    // MARK: The keys

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        // With Alt they lead back and forward, and a step farther away.
        if (e.KeyStatus.IsMenuKeyDown) return;
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var page = _way.ActualHeight - 2 * _pen.Row;
        switch (e.Key)
        {
            case VirtualKey.C when ctrl: Copy(Open); break;
            case VirtualKey.A when ctrl: All(); break;
            case VirtualKey.Up when !ctrl && Opens != null: Step(-1); break;
            case VirtualKey.Down when !ctrl && Opens != null: Step(1); break;
            case VirtualKey.Up when !ctrl: Read(_at - 3 * _pen.Row); break;
            case VirtualKey.Down when !ctrl: Read(_at + 3 * _pen.Row); break;
            case VirtualKey.PageUp: Read(_at - page); break;
            case VirtualKey.PageDown: Read(_at + page); break;
            case VirtualKey.Home: Read(0); break;
            case VirtualKey.End: if (More.Newer) Follow(); else Read(End); break;
            default: return;
        }
        e.Handled = true;

        void Read(double y)
        {
            (_follows, _resumes) = (y >= End - AtEnd && !More.Newer, false);
            To(y);
            Hover();
            Tell();
        }
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new LogPeer(this);

    /// <summary>The lines in sight, and where on the page each is.</summary>
    internal IEnumerable<(LogLine Line, Rect Box)> InSight()
    {
        for (var i = _layout.At(_at) ?? int.MaxValue; i < _layout.Items.Count && _layout.Items[i].Y < _at + _way.ActualHeight; i++)
        {
            var item = _layout.Items[i];
            var (top, bottom) = (Math.Max(0, item.Y - _at), Math.Min(_way.ActualHeight, item.Bottom - _at));
            if (bottom > top) yield return (item.Line, new(0, top, _way.ActualWidth, bottom - top));
        }
    }

    /// <summary>What is written there can be marked: the pointer says so, where a press does nothing else.</summary>
    private sealed partial class Letters : Grid
    {
        public Letters(CanvasVirtualControl canvas)
        {
            Children.Add(canvas);
            Reads(true);
        }

        public void Reads(bool only) => ProtectedCursor = InputSystemCursor.Create(only ? InputSystemCursorShape.IBeam : InputSystemCursorShape.Arrow);
    }
}
