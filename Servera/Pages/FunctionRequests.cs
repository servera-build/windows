using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Servera.Core;
using Servera.Core.Log;
using Servera.Core.Model;
using Servera.Look;

namespace Servera.Pages;

/// <summary>What a function was asked lately, and how it went. A request folds out what it printed.</summary>
/// <param name="logs">Leads to all it writes.</param>
internal sealed partial class FunctionRequests(OpenService open, Action logs) : ServicePart
{
    private const int First = 5;
    private readonly List<(Row Row, DateTimeOffset At, string Before)> _times = [];
    /// <summary>What is folded out is the one that was pressed, also when the next has been answered.</summary>
    private readonly Dictionary<string, Printed> _open = [];
    private FunctionActivity? _activity;
    private IReadOnlyList<string> _order = Array.Empty<string>();
    private IReadOnlyList<Invocation> _rows = Array.Empty<Invocation>();
    private bool _asked, _all;

    /// <summary>How many of it run now, once that is known.</summary>
    public int? Running => _activity?.Running;

    public override async Task Load()
    {
        if (await open.Ask("function-activity", Answers.Default.FunctionActivity) is { } activity) (_activity, _rows) = (activity, activity.Asked(ref _order));
        _asked = true;
        Lay();
    }

    public override void Tick(DateTimeOffset now) { foreach (var (row, at, before) in _times) row.Value = before + Format.Ago(at, now); }

    protected override void Lay()
    {
        _times.Clear();
        var pane = new Pane();
        Fill(pane);
        Show(pane);
        Tick(DateTimeOffset.Now);
        Visibility = pane.Children.Count == 0 || _activity?.Serverless == false ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Fill(Pane pane)
    {
        if (_activity == null)
        {
            if (!_asked) return;
            pane.Add(new Row("Its requests could not be read"));
            pane.Add(Row.More("Try Again", () => _ = Load()));
            return;
        }
        if (_activity.Failure is { } error) pane.Add(new Row("Its last start failed", Parts.Dot(Tone.Danger), error, bad: true, open: logs));
        // What broke is there in any case.
        var shown = _all ? _rows : _rows.Where((one, i) => i < First || one.Broke).ToArray();
        foreach (var one in shown) pane.Add(Of(one));
        if (_rows.Count > shown.Count) pane.Add(Row.More($"Show {_rows.Count - shown.Count} More", () => { _all = true; Lay(); }, dots: true));
        if (_rows.Count == 0) pane.Add(new Row("No recent requests"));
    }

    private Row Of(Invocation one)
    {
        var took = one.Broke ? "" : $"{(one.Cold == true ? "cold start, " : "")}{(one.Status < 400 ? Format.Latency(one.DurationMs) : one.Status)}   ";
        Row row = null!;
        row = new(Title(), one.Broke ? Parts.Dot(Tone.Danger) : Row.NoDot(), one.Trouble, bad: true, value: "", before: one.Method, folds: Fold, folded: _open.ContainsKey(one.Key), turned: folded =>
        {
            if (!folded && _open.Remove(one.Key, out var gone)) gone.Close();
            row.Title = Title();
        });
        _times.Add((row, one.Date, Wide || one.Status >= 400 ? took : ""));
        return row;

        string Title() => (_open.TryGetValue(one.Key, out var it) ? it.Request.Path : one.Place).Breaking();

        UIElement Fold()
        {
            if (!_open.TryGetValue(one.Key, out var it))
            {
                _open[one.Key] = it = new(open, one);
                _ = it.Read();
            }
            return it.Shown(Wide);
        }
    }

    /// <summary>What the function wrote for one request.</summary>
    private sealed class Printed(OpenService open, Invocation request)
    {
        private readonly CancellationTokenSource _stop = new();
        private IReadOnlyList<LogRecord>? _lines;
        private bool _failed;
        /// <summary>Where it says so.</summary>
        private Border? _place;

        public Invocation Request => request;

        public void Close() => _stop.Cancel();

        /// <summary>A line can be read a moment after it was printed.</summary>
        public async Task Read()
        {
            var source = open.Installation.Logs(open.Project.Project.Id, open.Project.Environment, open.Item.Service.Id);
            for (var times = 0; times < 10; times++)
            {
                try
                {
                    var lines = (await source.Page("", request.Span, limit: 200, stop: _stop.Token)).Lines.Where(request.Wrote).ToArray();
                    if (_failed || lines.Length != _lines?.Count) { (_lines, _failed) = (lines, false); Say(); }
                }
                catch (LogUnread) { if (_lines == null && !_failed) { _failed = true; Say(); } }
                catch (OperationCanceledException) { return; }
                if (DateTimeOffset.Now - request.Date > TimeSpan.FromSeconds(10)) return;
                try { await Task.Delay(1000, _stop.Token); } catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>It stands in another row each time these are laid out.</summary>
        public UIElement Shown(bool wide)
        {
            var facts = Text.Say(request.Exactly, "caption", "fg-muted", on: Ground.Pane).Digits();
            facts.TextWrapping = TextWrapping.Wrap;
            _place = new() { MinHeight = 20 };
            Say();
            return new StackPanel { Spacing = 8, Padding = new(wide ? 44 : 20, 2, 20, 20), Children = { facts, _place } };
        }

        private void Say()
        {
            if (_place == null) return;
            if (_lines is not { Count: > 0 })
            {
                _place.Child = Text.Say(_failed ? "Its log could not be read" : _lines == null ? "" : "It printed nothing", ink: "fg-muted", on: Ground.Pane);
                return;
            }
            var all = new StackPanel();
            foreach (var line in _lines)
            {
                var says = Text.Say(LogText.Plain(line.Message), "caption", on: Ground.Pane);
                (says.FontFamily, says.TextWrapping, says.IsTextSelectionEnabled, says.LineHeight, says.Margin) = (Text.Code, TextWrapping.Wrap, true, says.FontSize + 8, new(12, 0, 12, 0));
                var row = new Grid { Children = { says } };
                if (line.Level == "error") row.Children.Add(new Rectangle { Width = 3, Fill = Inks.Of("danger", Ground.Pane), HorizontalAlignment = HorizontalAlignment.Left });
                all.Children.Add(row);
            }
            // Its lines stand under the words over them, the bar of an error before those.
            _place.Child = new ScrollViewer { Content = all, Margin = new(-12, 0, 0, 0), MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Disabled };
        }
    }
}
