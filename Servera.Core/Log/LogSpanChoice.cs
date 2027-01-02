namespace Servera.Core.Log;

/// <summary>A span while someone chooses it: two days, and a time on each. The first day that is taken is taken whole, a later one ends the span.</summary>
public sealed class LogSpanChoice
{
    private readonly DateTimeOffset _now;
    /// <summary>The next day that is taken begins a span.</summary>
    private bool _begins = true;

    public LogSpanChoice(LogSpan span, DateTimeOffset now)
    {
        (_now, From, Until) = (now, span.Start(now), span.End ?? now);
        // Back from now it begins on a whole minute.
        if (span.Back != null) From = From.AddTicks(-(From.Ticks % TimeSpan.TicksPerMinute));
        // What ends at midnight ends with the day before.
        (First, Last) = (From.LocalDateTime.Date, Until.LocalDateTime.AddMilliseconds(-1).Date);
    }

    public DateTimeOffset From { get; private set; }
    public DateTimeOffset Until { get; private set; }

    /// <summary>
    /// The days of both. They are kept by themselves: read back from the times, the "0" that begins "09:30" would make the last
    /// one the day before.
    /// </summary>
    public DateTime First { get; private set; }
    public DateTime Last { get; private set; }

    public void Take(DateTime day)
    {
        if (_begins || day < First) (From, First, _begins) = (new(day), day, false); else _begins = true;
        var end = LogSpan.At(1440, day);
        (Last, Until) = (day, end < _now ? end : _now);
    }

    /// <param name="minute">Of its first day.</param>
    public void Begin(int minute) => From = LogSpan.At(minute, First);

    /// <param name="minute">Of its last day.</param>
    public void End(int minute) => Until = LogSpan.At(minute, Last);

    public bool Fits => From < Until;

    /// <summary>What is chosen. One that ends now goes on with the time.</summary>
    public LogSpan Span => new(LogSpan.Text(From), Until == _now ? null : LogSpan.Text(Until));
}
