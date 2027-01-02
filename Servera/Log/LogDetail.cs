using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Shapes;
using Servera.Core;
using Servera.Core.Log;
using Servera.Core.Model;
using Servera.Look;

namespace Servera.Log;

/// <summary>What the page does for the open line.</summary>
/// <param name="Open">Another line instead.</param>
/// <param name="Narrow">The search with one more condition.</param>
/// <param name="All">Every line of that time, without a search.</param>
/// <param name="Deployment">Of a service.</param>
internal sealed record LogWays(Action<long> Open, Action<string> Narrow, Action All, Action<Guid, Guid> Deployment, Action Close);

/// <summary>One message: what it says, its fields, where it was written, and what came around it.</summary>
internal sealed partial class LogDetail : LogSide
{
    /// <summary>How many of its service's messages are shown before and after it, and the lines read to find them.</summary>
    private const int Each = 5, Reads = 50;
    private readonly Installation _installation;
    private readonly OpenProject _project;
    private readonly Guid? _service;
    private readonly bool _replicas;
    private readonly LogSource _source;
    private readonly LogWays _ways;
    private readonly CancellationTokenSource _stop = new();

    private long _id;
    private int _turn;
    /// <summary>The message as far as the list has it, and the lines around it as they were read.</summary>
    private IReadOnlyList<LogRecord> _listed = Array.Empty<LogRecord>(), _near = Array.Empty<LogRecord>();
    private IReadOnlyList<LogLine> _read = Array.Empty<LogLine>();
    private bool _shows, _searched, _gone;
    private string? _failure;
    private IReadOnlyList<Deployment> _deployments = Array.Empty<Deployment>();
    private Guid? _asked;
    /// <summary>What is on display by now.</summary>
    private object? _said, _saidAround;

    /// <param name="service">Whose lines these are, where it is one service's.</param>
    /// <param name="replicas">Something here runs more than once.</param>
    /// <param name="beside">It stands beside the list, not over it.</param>
    public LogDetail(Installation installation, OpenProject project, Guid? service, bool replicas, LogSource source, LogWays ways, bool beside) : base("Line", ways.Narrow, ways.Close, beside) =>
        (_installation, _project, _service, _replicas, _source, _ways) = (installation, project, service, replicas, source, ways);

    public override void Close()
    {
        _turn++;
        _stop.Cancel();
    }

    /// <param name="listed">The message the line is part of, as far as the list has it.</param>
    /// <param name="around">The lines around it are shown: the list beside it does not.</param>
    /// <param name="all">There is a search to leave.</param>
    public void Show(long id, IReadOnlyList<LogRecord> listed, bool around, bool all)
    {
        var other = id != _id;
        var asks = other || around && !_shows;
        // One that left the list is known still.
        if (other || listed.Count > 0) _listed = listed;
        (_id, _shows, _searched) = (id, around, all);
        if (other)
        {
            (_gone, _failure) = (false, null);
            // Its neighbours are often known: the one before was one of them.
            if (_near.All(one => one.Id != id)) (_near, _read) = (Array.Empty<LogRecord>(), Array.Empty<LogLine>());
            Begin();
        }
        Say();
        if (asks) _ = Look();
    }

    /// <summary>What came around it. Of the newest line more is still to come.</summary>
    private async Task Look()
    {
        var turn = ++_turn;
        try
        {
            while (_shows || _listed.Count == 0)
            {
                var page = await _source.Around(_id, Reads, _stop.Token);
                if (turn != _turn) return;
                (_gone, _failure, _near, _read) = (page == null && _listed.Count == 0, null, page?.Lines ?? [], page?.Read ?? []);
                Say();
                var at = _read.ToList().FindIndex(one => one.Id == _id);
                if (at < 0 || _read.Count - at > Each) return;
                await Task.Delay(TimeSpan.FromSeconds(4), _stop.Token);
                if (turn != _turn) return;
            }
        }
        catch (LogUnread e)
        {
            if (turn != _turn || _near.Count > 0) return;
            _failure = e.Message;
            Say();
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Among all the lines of its service it is whole; the list may show only those that were searched for.</summary>
    private IReadOnlyList<LogRecord> Whole
    {
        get
        {
            var at = _read.ToList().FindIndex(one => one.Id == _id);
            var alone = at < 0 ? Array.Empty<LogRecord>() : LogMessages.Of(_read).Message(at).Select(one => _near[one]).ToArray();
            var found = alone.Length > _listed.Count ? alone : _listed;
            return _service != null && found.Count > 0 && found[0].Service != _service ? Array.Empty<LogRecord>() : found;
        }
    }

    // MARK: What it shows

    private void Say()
    {
        var message = Whole;
        var known = message.Count > 0 && _deployments.FirstOrDefault(one => $"{one.Id}".Equals(message[0].Deployment, StringComparison.OrdinalIgnoreCase)) is { } found ? found : null;
        var said = (string.Join(',', message.Select(one => one.Id)), known?.Id, _gone, message.Count == 0 ? _failure : null);
        if (!said.Equals(_said))
        {
            _said = said;
            var text = string.Join('\n', message.Select(one => LogText.Plain(one.Message))).TrimEnd();
            Head(message.Count == 0 ? null : message[0], text);
            Said.Children.Clear();
            if (message.Count > 0) Line(message[0], text, message.Count, known);
            else if (_failure is { } why && !_gone) Said.Children.Add(Nothing(why, ("Try Again", () => _ = Look())));
            else if (!_gone) foreach (var bone in new[] { Parts.Bone(double.NaN, On), Parts.Bone(220, On), Parts.Bone(160, On), Parts.Bone(120, On) }) Said.Children.Add(bone);
        }
        if (message.Count > 0 && message[0] is { Service: { } service, Deployment.Length: > 0 } && known == null && _asked != service) _ = Deployments(service);
        Neighbours(message.Count > 0);
    }

    private void Head(LogRecord? line, string text)
    {
        if (line == null) { Head(_gone ? "No longer kept" : ""); return; }
        var more = Sign(Icons.Ellipsis, "More", null);
        more.Click += (_, _) =>
        {
            var menu = Parts.Menu();
            menu.Items.Add(Parts.Item("Copy Link", () => Parts.Take(new Uri(_installation.Address, Place.Address(_project.Project.Id, _project.Environment, _service, _id)).AbsoluteUri)));
            menu.Items.Add(Parts.Item("Copy as JSON", () => Parts.Take(line.Json(text, _project.Project.Id, _project.Environment, reads: true))));
            menu.ShowAt(more, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight });
        };
        Head(LogText.Exact(line.At), Parts.Copy(text.Replace("\n", "\r\n"), "Copy", On), more);
    }

    private void Line(LogRecord line, string text, int count, Deployment? known)
    {
        // One space before a line is a habit of some programs.
        var plain = text.StartsWith(' ') && !text.StartsWith("  ", StringComparison.Ordinal) ? text[1..] : text;
        if (count > 1 || line.Line.Text != "") Said.Children.Add(Message(plain));
        if (line.Facts is { Count: > 0 } facts) Said.Children.Add(Group(facts.Select(fact => Fact(fact.Name, fact.Value, fact.Asked ? LogQuery.Filter(fact.Name, fact.Value) : null, mono: true))));
        var where = new List<Button>();
        if (_service == null) where.Add(Fact("Service", line.ServiceName, LogQuery.Filter("service", line.ServiceName)));
        where.Add(Fact("Level", line.Level switch { "error" => "Error", "warn" => "Warning", "info" => "Info", "debug" => "Debug", _ => line.Level }, LogQuery.Filter("level", line.Level)));
        if (line.Deployment != "")
        {
            (string, Action)? opens = known != null && line.Service is { } service ? ("Open Deployment", () => _ways.Deployment(service, known.Id)) : null;
            where.Add(Fact("Deployment", known?.Title(null, _deployments) ?? line.Deployment[..Math.Min(8, line.Deployment.Length)], LogQuery.Filter("deployment", line.Deployment), more: opens));
        }
        if (_replicas && line.Replica != "") where.Add(Fact("Replica", LogRecord.Name(line.Replica), LogQuery.Filter("replica", line.Replica)));
        if (line.Stream != "stdout") where.Add(Fact("Stream", line.Stream, LogQuery.Filter("stream", line.Stream)));
        Said.Children.Add(Group(where));
    }

    /// <summary>The deployment that wrote it is called by what it brought.</summary>
    private async Task Deployments(Guid service)
    {
        _asked = service;
        if (await _installation.Ask(service, "deployments", _project.Environment, Answers.Default.IReadOnlyListDeployment) is not { } all || _asked != service) return;
        _deployments = all;
        Say();
    }

    // MARK: What came around it

    private void Neighbours(bool shown)
    {
        var messages = LogMessages.Of(_read);
        var firsts = shown && _shows ? Enumerable.Range(0, _read.Count).Where(messages.Begins).ToArray() : [];
        var at = _read.ToList().FindIndex(one => one.Id == _id);
        // The line it is reached by may be any of the message's.
        var here = Array.FindLastIndex(firsts, one => one <= at);
        var lines = at < 0 || here < 0 || firsts.Length < 2 ? Array.Empty<LogLine>() : firsts[Math.Max(0, here - Each)..Math.Min(firsts.Length, here + Each + 1)].Select(one => _read[one]).ToArray();
        var said = (string.Join(',', lines.Select(line => line.Id)), lines.Length == 0 ? 0 : _read[firsts[here]].Id, _searched);
        if (said.Equals(_saidAround)) return;
        _saidAround = said;
        Near("Before and After", lines, lines.Length == 0 ? null : _read[firsts[here]].Id, _ways.Open, _searched ? ("Show All", _ways.All) : null);
    }
}
