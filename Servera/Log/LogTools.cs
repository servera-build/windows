using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Servera.Log;

/// <summary>What stands over lines: which of them, their search, and what else can be done at its side, or under it where both have no room.</summary>
internal sealed partial class LogTools : Panel
{
    /// <summary>The least the search can be read in.</summary>
    private const double Least = 144, Gap = 8, Tall = 60;
    private readonly FrameworkElement? _lead;
    private readonly FrameworkElement _search, _trail;

    /// <param name="lead">Before the search, or in a line of its own over it.</param>
    public LogTools(FrameworkElement? lead, FrameworkElement search, FrameworkElement trail)
    {
        (_lead, _search, _trail) = (lead, search, trail);
        foreach (var one in new[] { lead, search, trail }) if (one != null) Children.Add(one);
    }

    public bool Wide { get; set { if (field != value) { field = value; InvalidateMeasure(); } } }

    /// <summary>The room the lead takes: at the side of the search, or over it.</summary>
    private Point Lead => _lead == null ? default : Wide ? new(_lead.DesiredSize.Width + Gap + 4, 0) : new(0, _lead.DesiredSize.Height + 10);

    private bool Shares(double width) => width - _trail.DesiredSize.Width - Gap >= Least;

    protected override Size MeasureOverride(Size available)
    {
        _lead?.Measure(new(double.PositiveInfinity, available.Height));
        _trail.Measure(new(double.PositiveInfinity, available.Height));
        var width = Math.Max(0, available.Width - Lead.X);
        var shares = Shares(width);
        _search.Measure(new(shares ? width - _trail.DesiredSize.Width - Gap : width, available.Height));
        var (a, b) = (_search.DesiredSize.Height, _trail.DesiredSize.Height);
        return new(available.Width, Lead.Y + (shares ? Math.Max(Wide ? Tall : 0, Math.Max(a, b)) : a + Gap + b));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (x, y) = (Lead.X, Lead.Y);
        var (trail, search, room, height) = (_trail.DesiredSize, _search.DesiredSize.Height, size.Width - x, size.Height - y);
        var shares = Shares(room);
        _lead?.Arrange(new(0, Wide ? (size.Height - _lead.DesiredSize.Height) / 2 : 0, _lead.DesiredSize.Width, _lead.DesiredSize.Height));
        _search.Arrange(new(x, y + (shares ? (height - search) / 2 : 0), Math.Min(shares ? room - trail.Width - Gap : room, _search.MaxWidth), search));
        _trail.Arrange(new(shares ? size.Width - trail.Width : x, y + (shares ? (height - trail.Height) / 2 : search + Gap), trail.Width, trail.Height));
        return size;
    }
}
