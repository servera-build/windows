using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Servera.Core.Log;
using Windows.Foundation;

namespace Servera.Log;

/// <summary>A log for a screen reader: the lines in sight, one after the other. They are only drawn, so nothing else tells of them.</summary>
internal sealed partial class LogPeer(LogView log) : FrameworkElementAutomationPeer(log)
{
    private Dictionary<long, LinePeer> _lines = [];

    private bool Opens => log.Opens != null;

    private void Press(LogLine line) => log.Press(line.Id);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
    protected override string GetClassNameCore() => nameof(LogView);

    protected override IList<AutomationPeer> GetChildrenCore()
    {
        var before = _lines;
        _lines = log.InSight().ToDictionary(one => one.Line.Id, one => before.GetValueOrDefault(one.Line.Id) ?? new LinePeer(this, one.Line));
        // The button to the newest line comes after them.
        return new List<AutomationPeer>([.. _lines.Values, .. base.GetChildrenCore() ?? []]);
    }

    /// <summary>Where a line is on the screen; nowhere when it is out of sight.</summary>
    private Rect Box(LogLine line)
    {
        var whole = GetBoundingRectangle();
        var box = log.InSight().FirstOrDefault(one => one.Line.Id == line.Id).Box;
        if (box.Height == 0 || log.ActualWidth == 0) return default;
        var scale = whole.Width / log.ActualWidth;
        return new(whole.X + box.X * scale, whole.Y + box.Y * scale, box.Width * scale, box.Height * scale);
    }

    /// <summary>One that opens can be pressed.</summary>
    private sealed partial class LinePeer(LogPeer log, LogLine line) : AutomationPeer, IInvokeProvider
    {
        public void Invoke() => log.Press(line);
        protected override object? GetPatternCore(PatternInterface pattern) => pattern == PatternInterface.Invoke && log.Opens ? this : null;
        protected override AutomationControlType GetAutomationControlTypeCore() => log.Opens ? AutomationControlType.Button : AutomationControlType.ListItem;
        protected override string GetNameCore() => line.Spoken;
        protected override string GetClassNameCore() => nameof(LogLine);
        protected override string GetAutomationIdCore() => $"line-{line.Id}";
        protected override Rect GetBoundingRectangleCore() => log.Box(line);
        protected override bool IsOffscreenCore() => log.Box(line).Height == 0;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
        protected override bool IsEnabledCore() => true;
    }
}
