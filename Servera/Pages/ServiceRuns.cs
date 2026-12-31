using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Servera.Core;
using Servera.Core.Model;
using Servera.Look;

namespace Servera.Pages;

/// <summary>The runs of a scheduled job: when the next one is due, and how the last ones went. A run folds out what it printed.</summary>
internal sealed partial class ServiceRuns(OpenService open) : ServicePart
{
    private const int First = 5;
    private readonly HashSet<Guid> _folded = [];
    private readonly List<(Row Row, Func<DateTimeOffset, string> Says)> _times = [];
    private CronRuns? _answer;
    private bool _asked;
    private IReadOnlyList<CronRun>? _older;

    public override bool Going => _answer?.Runs?.Any(one => one.Status == "running") == true;

    public override async Task Load()
    {
        _answer = await open.Ask($"cron-runs?limit={First + 1}", Answers.Default.CronRuns) ?? _answer;
        _asked = true;
        if (_older != null) await More(); else Lay();
    }

    private async Task More()
    {
        _older = (await open.Ask("cron-runs", Answers.Default.CronRuns))?.Runs ?? _older;
        Lay();
    }

    public override void Tick(DateTimeOffset now) { foreach (var (row, says) in _times) row.Value = says(now); }

    protected override void Lay()
    {
        _times.Clear();
        var pane = new Pane();
        Fill(pane);
        Show(pane);
        Tick(DateTimeOffset.Now);
        Visibility = pane.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Fill(Pane pane)
    {
        if (_answer == null)
        {
            // On its way: that it could not be read is known later.
            if (!_asked) return;
            pane.Add(new Row("Its runs could not be read"));
            pane.Add(Row.More("Try Again", () => _ = Load()));
            return;
        }
        var newest = _answer.Runs ?? [];
        var runs = _older == null ? newest.Take(First).ToArray() : newest.Concat(_older).DistinctBy(one => one.Id).ToArray();
        // The schedule goes on without the service, but nothing runs then, and no request is sent from a preview.
        if (open.Item.Condition.Serves && !open.Item.OnlyByHand(open.Project.Preview) && _answer.NextRunAt is { } next)
        {
            Timed(new Row(runs.Length == 0 ? "First run" : "Next run", Row.NoDot(), value: "", aligned: true), now => next - now > TimeSpan.FromSeconds(30) ? Format.Ago(next, now) : "any moment");
        }
        foreach (var run in runs) Timed(Of(run), now => run.Status == "running" ? Format.Stopwatch(now - run.StartedAt) : Format.Ago(run.StartedAt, now));
        if (_older == null && newest.Count > First) pane.Add(Row.More("Show Older", () => _ = More(), dots: true));

        void Timed(Row row, Func<DateTimeOffset, string> says)
        {
            _times.Add((row, says));
            pane.Add(row);
        }
    }

    private Row Of(CronRun run)
    {
        var (title, note) = run.Words;
        if (run.Status == "skipped") return new(title, Row.NoDot(), note, value: "", aligned: true);
        var (running, failed) = (run.Status == "running", run.Status == "failed");
        var dot = running ? Parts.Dot(Tone.Warning, busy: true) : failed ? Parts.Dot(Tone.Danger) : Row.NoDot();
        return new(title, dot, note, bad: failed, value: "", folds: () => Printed(run), folded: _folded.Contains(run.Id), turned: folded => { if (folded) _folded.Add(run.Id); else _folded.Remove(run.Id); });
    }

    private StackPanel Printed(CronRun run)
    {
        var (text, cut) = run.Printed;
        var by = run.Trigger == "manual" ? $"Run by {(run.TriggeredByName is { Length: > 0 } name ? name : "hand")}" : null;
        var code = run.ExitCode is { } exit and not 0 ? $"Exit code {exit}" : null;
        var facts = Text.Say(string.Join(" · ", new[] { by, code, Format.DateTime(run.StartedAt), cut ? "the end of what it printed" : null }.Where(one => one != null)), "caption", "fg-muted", on: Ground.Pane).Digits();
        facts.TextWrapping = TextWrapping.Wrap;
        var head = new Grid { MinHeight = 32, ColumnSpacing = 16, ColumnDefinitions = { new() { Width = new(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } }, Children = { facts } };
        var all = new StackPanel { Spacing = 4, Padding = new(Wide ? 44 : 20, 0, 10, 16), Children = { head } };
        if (text.Length == 0)
        {
            all.Children.Add(Text.Say(run.Status == "running" ? "Nothing printed yet" : "It printed nothing", ink: "fg-muted", on: Ground.Pane));
            return all;
        }
        var copy = Parts.Copy(text, "Copy Output", Ground.Pane);
        Grid.SetColumn(copy, 1);
        head.Children.Add(copy);
        var lines = Text.Say(text.TrimEnd(), "caption", on: Ground.Pane);
        (lines.FontFamily, lines.TextWrapping, lines.IsTextSelectionEnabled, lines.LineHeight, lines.Margin) = (Text.Code, TextWrapping.Wrap, true, lines.FontSize + 8, new(0, 0, 12, 0));
        // Its end is what says how it went.
        var way = new ScrollViewer { Content = lines, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        way.Loaded += (_, _) => way.ChangeView(null, way.ScrollableHeight, null, disableAnimation: true);
        all.Children.Add(way);
        return all;
    }
}
