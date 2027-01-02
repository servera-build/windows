using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Servera.Core;
using Servera.Core.Log;
using Servera.Look;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Servera.Log;

/// <summary>
/// How much was written over the span, and how much of it failed: a low map of the lines under it. Pressing a bar goes into its
/// step of time, dragging over some goes into theirs.
/// </summary>
internal sealed partial class LogHistogram : UserControl
{
    private const double Tall = 40;
    private readonly Action<LogSpan> _pick;
    private readonly CanvasControl _canvas = new();
    /// <summary>
    /// The canvas stands in it alone: it never lets go of what it stood in. If that led here, all of the page would stay for
    /// good.
    /// </summary>
    private readonly Grid _ground;
    private readonly CanvasTextFormat _clock = new() { FontFamily = Text.InterFile, FontSize = (float)(DesignTokens.Type("micro") * Math.Min(new UISettings().TextScaleFactor, 1.3)), WordWrapping = CanvasWordWrapping.NoWrap, HorizontalAlignment = CanvasHorizontalAlignment.Center, VerticalAlignment = CanvasVerticalAlignment.Center };
    // What is pointed at, in words.
    private readonly TextBlock _when = Text.Say("", "caption", "fg-muted", on: Ground.Over).Digits(), _lines = Text.Say("", "caption", on: Ground.Over).Digits(), _errors = Text.Say("", "caption", on: Ground.Over).Digits();
    private readonly StackPanel _failed;
    private readonly Border _said;
    private int? _at, _start;

    public LogHistogram(Action<LogSpan> pick)
    {
        _pick = pick;
        var dot = Parts.Dot(Tone.Danger);
        (dot.Width, dot.Height) = (6, 6);
        _failed = new() { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, _errors } };
        _said = Parts.Raised(new StackPanel { Spacing = 2, Margin = new(12, 8, 12, 8), Children = { _when, _lines, _failed } }, "control");
        (_said.Visibility, _said.IsHitTestVisible) = (Visibility.Collapsed, false);
        Canvas.SetTop(_said, 64);
        // It takes no room of its own under the bars.
        var over = new Canvas { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Children = { _said } };
        var hand = new Grid { Height = Tall + 4, VerticalAlignment = VerticalAlignment.Top, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _ground = new() { Children = { _canvas } };
        Content = new Grid { Height = 60, Children = { _ground, hand, over } };
        _canvas.Draw += Draw;
        _said.SizeChanged += (_, _) => Place();
        hand.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(hand).Properties.IsLeftButtonPressed || Index(e) is not { } at) return;
            // Who gets the keys is said by what comes of it.
            e.Handled = true;
            (_start, _at) = (at, at);
            hand.CapturePointer(e.Pointer);
            Point();
        };
        hand.PointerMoved += (_, e) => { _at = Index(e); Point(); };
        hand.PointerReleased += (_, e) =>
        {
            var (bars, range) = (Bars, _start == null ? null : Pointed);
            (_start, _at) = (null, null);
            hand.ReleasePointerCapture(e.Pointer);
            Point();
            if (range is var (from, until) && (until > from || bars[from].Total > 0)) _pick(new(bars[from].At, bars[until].At + Step));
        };
        hand.PointerCaptureLost += (_, _) => Cancel();
        hand.PointerExited += (_, _) => { if (_start == null) { _at = null; Point(); } };

        int? Index(PointerRoutedEventArgs e) => Bars.Count == 0 ? null : (int)Math.Clamp(e.GetCurrentPoint(hand).Position.X / ActualWidth * Bars.Count, 0, Bars.Count - 1);
    }

    public IReadOnlyList<LogBar> Bars
    {
        get;
        set
        {
            if (field.SequenceEqual(value)) return;
            field = value;
            AutomationProperties.SetName(this, value.Count == 0 ? "Lines over time" : $"Lines over time, {Format.Plural(value.Sum(one => one.Total), "line")}, {Format.Plural(value.Sum(one => one.Errors), "error")}");
            Point();
        }
    } = Array.Empty<LogBar>();

    /// <summary>What was begun to be dragged over is let go.</summary>
    /// <returns>Whether there was any of it.</returns>
    public bool Cancel()
    {
        if (_start == null) return false;
        (_start, _at) = (null, null);
        Point();
        return true;
    }

    /// <summary>It turned light or dark.</summary>
    public void Dress() => _canvas.Invalidate();

    /// <summary>Nobody looks at it any more: it and its canvas would hold each other.</summary>
    public void Close()
    {
        ((Grid)Content).Children.Remove(_ground);
        _canvas.Draw -= Draw;
        _canvas.RemoveFromVisualTree();
    }

    private TimeSpan Step => Bars.Count > 1 ? Bars[1].At - Bars[0].At : TimeSpan.FromMinutes(1);

    /// <summary>What is pointed at: a step, or all of them from where the drag began.</summary>
    private (int From, int Until)? Pointed
    {
        get
        {
            if (_at is not { } at || at >= Bars.Count) return null;
            var other = Math.Min(_start ?? at, Bars.Count - 1);
            return (Math.Min(at, other), Math.Max(at, other));
        }
    }

    private void Point()
    {
        _canvas.Invalidate();
        _said.Visibility = Pointed == null ? Visibility.Collapsed : Visibility.Visible;
        if (Pointed is not var (from, until)) return;
        var seen = Bars.Skip(from).Take(until - from + 1).ToArray();
        _when.Text = new LogSpan(Bars[from].At, Bars[until].At + Step).Name(DateTimeOffset.Now);
        _lines.Text = Format.Plural(seen.Sum(one => one.Total), "line");
        var errors = seen.Sum(one => one.Errors);
        _errors.Text = Format.Plural(errors, "error");
        _failed.Visibility = errors > 0 ? Visibility.Visible : Visibility.Collapsed;
        Place();
    }

    /// <summary>Under the place it is about, and never over the edges.</summary>
    private void Place()
    {
        if (Pointed is var (from, until)) Canvas.SetLeft(_said, Math.Clamp((from + until + 1) / 2.0 / Bars.Count * ActualWidth - _said.ActualWidth / 2, 0, Math.Max(0, ActualWidth - _said.ActualWidth)));
    }

    private void Draw(CanvasControl canvas, CanvasDrawEventArgs e)
    {
        var (to, width, pointed) = (e.DrawingSession, canvas.ActualWidth, Pointed);
        var none = Inks.Colour("surface-2");
        if (Bars.Count == 0) { to.FillRoundedRectangle(0, (float)Tall - 2, (float)width, 2, 1, 1, none); return; }
        var (most, each) = (Math.Max(1, Bars.Max(one => one.Total)), width / Bars.Count);
        // The foot of a bar is cut where they all stand, so only its upper corners are round.
        using (to.CreateLayer(1, new Rect(0, 0, width, Tall)))
        {
            for (var i = 0; i < Bars.Count; i++)
            {
                var (bar, here) = (Bars[i], pointed is var (from, until) && from <= i && i <= until);
                var faint = _start != null && !here ? 0.4 : 1;
                var (x, wide) = ((float)(i * each + (each > 3 ? 1 : 0.25)), (float)Math.Max(0.5, each - (each > 3 ? 2 : 0.5)));
                if (bar.Total == 0) { to.FillRectangle(x, (float)Tall - 2, wide, 2, Faint(none, faint)); continue; }
                var tall = Math.Max(2, (double)bar.Total / most * Tall);
                Fill(tall, Faint(Inks.Colour("fg-subtle"), (here ? 0.6 : 0.3) * faint));
                if (bar.Errors > 0) Fill(Math.Max(2, (double)bar.Errors / bar.Total * tall), Faint(Inks.Colour("danger"), faint));

                void Fill(double high, Color ink)
                {
                    var round = high < tall ? 0 : (float)Math.Min(2, Math.Min(tall, wide) / 2);
                    to.FillRoundedRectangle(x, (float)(Tall - high), wide, (float)high + 2, round, round, ink);
                }
            }
        }
        foreach (var (name, x) in TimeTicks.Marks(Bars[0].At, Bars[^1].At + Step, width, Wide)) to.DrawText(name, (float)x, (float)Tall + 12, Inks.Colour("fg-subtle"), _clock);

        double Wide(string name)
        {
            using var written = new CanvasTextLayout(canvas, name, _clock, 0, 0);
            return written.LayoutBounds.Width;
        }
    }

    private static Color Faint(Color color, double strength) => Color.FromArgb((byte)(color.A * strength), color.R, color.G, color.B);
}
