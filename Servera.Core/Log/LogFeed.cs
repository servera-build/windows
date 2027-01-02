namespace Servera.Core.Log;

public enum LogStatus { Loading, Ready, Failed }

/// <summary>
/// The lines of one search: the newest first, older and newer ones as the reader comes to them, and new ones as they are written.
/// A span someone chose is kept to; without one it grows as the reader goes back.
/// </summary>
/// <param name="asked">The span that was chosen.</param>
/// <param name="at">The line to begin at instead of the newest.</param>
public sealed class LogFeed(ILogSource source, string q = "", LogSpan? asked = null, long? at = null, TimeProvider? clock = null)
{
    /// <summary>
    /// How far a feed looks back by itself: a busy place shows its last hour, a quiet one its week, or its month where the
    /// installation keeps one.
    /// </summary>
    private static readonly string[] Back = ["1h", "24h", "168h", "720h"];
    /// <summary>With fewer lines than this it looks further.</summary>
    private const int Enough = 40;
    private const int CatchUp = 500;
    /// <summary>Lines kept while following: above the first number the oldest are let go, down to the second.</summary>
    private const int Many = 6000, Keep = 5000;
    /// <summary>Lines that may gather below someone who reads further up; then the feed waits for them.</summary>
    private const int Ahead = 2000;
    /// <summary>Looking further may take this long; then what there is shows, and the rest is added above it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(400), Every = TimeSpan.FromSeconds(2);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly CancellationTokenSource _stop = new();
    /// <summary>Whatever was asked in an earlier turn no longer matters.</summary>
    private int _turn;
    private bool _askingOlder, _askingNewer;
    private bool _away;
    /// <summary>It leaves what is on display for the newest lines, and tries until it has them.</summary>
    private bool _jumps;
    private int _gathered, _silent;
    /// <summary>How far it has looked by itself, and before which moment.</summary>
    private int _reach;
    private bool _chosen = asked != null;
    private DateTimeOffset? _centre;

    /// <summary>Something of what it says is another now.</summary>
    public event Action? Changed;

    public string Q => q;
    /// <summary>What it looks for, to be marked where it stands.</summary>
    public IReadOnlyList<string> Words { get; } = LogQuery.Words(q);
    public LogStatus Status { get; private set; }
    /// <summary>Why nothing could be read, and whether the search is at fault.</summary>
    public (string Why, bool Unreadable) Failure { get; private set; } = ("", false);
    public IReadOnlyList<LogRecord> Records { get; private set; } = [];
    /// <summary>The same lines as they are read.</summary>
    public IReadOnlyList<LogLine> Lines { get; private set; } = [];
    /// <summary>The span the lines are from.</summary>
    public LogSpan Span { get; private set; } = asked ?? new(Back[0]);
    /// <summary>There is more before the first line, and after the last.</summary>
    public bool HasOlder { get; private set; }
    public bool HasNewer { get; private set; }
    /// <summary>The server has stopped answering; the feed goes on asking.</summary>
    public bool Lost { get; private set; }
    /// <summary>The line that is, or comes just before, the one it began at.</summary>
    public long? Start { get; private set; }

    /// <summary>Reads for as long as someone shows it.</summary>
    public async Task Run()
    {
        await Begin();
        while (!_stop.IsCancellationRequested)
        {
            try { await Task.Delay(Every, _clock, _stop.Token); }
            catch (OperationCanceledException) { return; }
            if (_jumps) { if (!_askingNewer) await Begin(atEnd: true); continue; }
            // Nobody has answered: it asks until somebody does, also where nothing new is to come.
            if (Status != LogStatus.Ready || Span.Until != null && !Lost) continue;
            if (_away && _gathered >= Ahead && !HasNewer) { HasNewer = true; Changed?.Invoke(); }
            if (!_away || !HasNewer || Lost) await Follow();
        }
    }

    /// <summary>Nobody shows it any more.</summary>
    public void Stop()
    {
        _turn++;
        _stop.Cancel();
    }

    public Task Retry() => Begin();

    /// <summary>Whether someone reads further up: nothing they read is taken away then.</summary>
    public void Reading(bool away)
    {
        if (away != _away) _gathered = 0;
        _away = away;
        // Who reads on before the newest lines are here stays where they are.
        if (away && _jumps) (_jumps, _turn, _askingOlder, _askingNewer) = (false, _turn + 1, false, false);
    }

    /// <summary>What comes before the first line.</summary>
    public async Task Older()
    {
        if (!HasOlder || _askingOlder || Records.Count == 0) return;
        _askingOlder = true;
        var (turn, before, reach) = (_turn, Records[0].Cursor(), _reach);
        try
        {
            var page = await source.Page(q, Span, before: before, stop: _stop.Token);
            // Nothing left in this span: one that holds an older line, if there is one.
            while (turn == _turn && page.Lines.Count == 0 && !page.More && CanWiden(reach)) page = await source.Page(q, Reaching(++reach), before: before, stop: _stop.Token);
            if (turn != _turn) return;
            HasOlder = page.More || page.Lines.Count > 0 && CanWiden(reach);
            if (page.Lines.Count > 0)
            {
                _reach = reach;
                (Span, Records, Lines) = (Reaching(reach), [.. page.Lines, .. Records], [.. page.Read, .. Lines]);
            }
            Changed?.Invoke();
        }
        // The next look up asks again.
        catch (Exception e) when (e is LogUnread or OperationCanceledException) { }
        finally { if (turn == _turn) _askingOlder = false; }
    }

    /// <summary>What comes after the last line.</summary>
    public Task Newer() => HasNewer && !_jumps ? Follow() : Task.CompletedTask;

    /// <summary>Leaves what is on display for the end of the span.</summary>
    public Task Newest() => Begin(atEnd: true);

    private bool CanWiden(int reach) => !_chosen && reach < Back.Length - 1;

    private LogSpan Reaching(int reach)
    {
        if (_chosen) return asked!;
        var back = new LogSpan(Back[reach]);
        if (_centre is not { } centre) return back;
        var from = (centre - back.Back!.Value).ToUnixTimeSeconds();
        return new(LogSpan.Text(DateTimeOffset.FromUnixTimeSeconds(from - from % 60)));
    }

    // MARK: How it begins

    private sealed record Found(int Reach, LogSpan Span, IReadOnlyList<LogRecord> Records, IReadOnlyList<LogLine> Lines, bool Older, bool Newer, long? Start = null);

    /// <summary>The first lines of a span: its newest, or the ones on both sides of the line it begins at.</summary>
    private async Task<Found> First(int reach, LogRecord? line)
    {
        var span = Reaching(reach);
        if (line == null)
        {
            var newest = await source.Page(q, span, stop: _stop.Token);
            return new(reach, span, newest.Lines, newest.Read, newest.More, false);
        }
        var both = await Task.WhenAll(source.Page(q, span, before: line.Cursor(1), stop: _stop.Token), source.Page(q, span, after: line.Cursor(), stop: _stop.Token));
        var (page, rest) = (both[0], both[1]);
        return new(reach, span, [.. page.Lines, .. rest.Lines], [.. page.Read, .. rest.Read], page.More, rest.More, (page.Lines.LastOrDefault() ?? rest.Lines.FirstOrDefault())?.Id);
    }

    private void Show(Found found)
    {
        (_reach, _silent, _jumps) = (found.Reach, 0, false);
        Span = found.Records.Count == 0 ? Reaching(found.Reach) : found.Span;
        (Records, Lines, Start) = (found.Records, found.Lines, found.Start);
        HasOlder = found.Older || found.Records.Count > 0 && CanWiden(found.Reach);
        HasNewer = found.Newer;
        (Lost, Status) = (false, LogStatus.Ready);
        Changed?.Invoke();
    }

    private async Task Begin(bool atEnd = false)
    {
        var turn = ++_turn;
        // What is asked meanwhile would be added to other lines than it was asked for.
        (_askingOlder, _askingNewer, _gathered, _jumps) = (true, true, 0, atEnd && Records.Count > 0);
        if (Status == LogStatus.Failed) { Status = LogStatus.Loading; Changed?.Invoke(); }
        try
        {
            var line = at is { } wanted && !atEnd ? (await source.Around(wanted, 1, _stop.Token))?.Lines.FirstOrDefault(one => one.Id == wanted) : null;
            if (turn != _turn) return;
            _centre = line?.At;
            _chosen = asked != null && (line == null || asked.Covers(line.At, _clock.GetUtcNow()));
            var found = await First(0, line);
            for (var reach = 0; turn == _turn && found.Records.Count < Enough && !found.Older && !found.Newer && CanWiden(reach);)
            {
                var further = First(++reach, line);
                if (found.Records.Count > 0 && await Task.WhenAny(further, Task.Delay(Patience, _clock, _stop.Token)) != further && turn == _turn) Show(found);
                try
                {
                    var more = await further;
                    // The span it is called by is the shortest that holds all of them.
                    found = more.Records.Count > found.Records.Count ? more : found with { Reach = reach };
                }
                catch (LogUnread) when (found.Records.Count > 0) { break; }
            }
            if (turn != _turn) return;
            (_askingOlder, _askingNewer) = (false, false);
            Show(found);
        }
        catch (OperationCanceledException) { }
        catch (LogUnread e)
        {
            if (turn != _turn) return;
            (_askingOlder, _askingNewer) = (false, false);
            // The lines on display stay there.
            if (_jumps) { if (Lost) return; Lost = true; }
            else (Status, Failure) = (LogStatus.Failed, (e.Message, e.Refused && q != ""));
            Changed?.Invoke();
        }
    }

    // MARK: How it goes on

    /// <summary>What comes after the last line: further down in the span, or written since.</summary>
    private async Task Follow()
    {
        if (_askingNewer) return;
        _askingNewer = true;
        var (turn, last) = (_turn, Records.LastOrDefault());
        try
        {
            var page = last != null ? await source.Page(q, Span, after: last.Cursor(), limit: CatchUp, stop: _stop.Token) : await source.Page(q, Span, stop: _stop.Token);
            if (turn != _turn) return;
            _silent = 0;
            // Too much was written meanwhile to read all of it: go on from the end.
            if (last != null && page.More && !_away && !HasNewer) { await Begin(atEnd: true); return; }
            if (!Lost && page.Lines.Count == 0 && (last == null || page.More == HasNewer)) return;
            Lost = false;
            if (page.Lines.Count > 0)
            {
                if (_away) _gathered += page.Lines.Count;
                (Records, Lines) = ([.. Records, .. page.Lines], [.. Lines, .. page.Read]);
                if (!_away && Records.Count > Many) (Records, Lines, HasOlder) = ([.. Records.Skip(Records.Count - Keep)], [.. Lines.Skip(Lines.Count - Keep)], true);
                if (last == null) (_reach, Span, HasOlder) = (0, Reaching(0), page.More || CanWiden(0));
            }
            if (last != null) HasNewer = page.More;
            Changed?.Invoke();
        }
        catch (OperationCanceledException) { }
        // One answer may go missing without a word about it.
        catch (LogUnread) { if (turn == _turn && ++_silent == 2) { Lost = true; Changed?.Invoke(); } }
        finally { if (turn == _turn) _askingNewer = false; }
    }
}
