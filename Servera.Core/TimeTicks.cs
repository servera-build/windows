namespace Servera.Core;

/// <summary>The round times of a span, for an axis: on the minute, the quarter, the hour, the day.</summary>
public sealed class TimeTicks
{
    private static readonly int[] Steps = [1, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400, 172_800, 345_600, 604_800];
    private readonly int _step;

    /// <param name="most">So many at most.</param>
    public TimeTicks(DateTimeOffset from, DateTimeOffset until, int most)
    {
        var length = (until - from).TotalSeconds;
        foreach (var step in Steps)
        {
            _step = step;
            // Over many days a noon between each two of them says nothing.
            if (step != Steps[^1] && (length / step > most + 1 || step < 86400 && length > 4 * 86400)) continue;
            At = Times(from, until, step);
            if (At.Count <= most) break;
        }
    }

    public IReadOnlyList<DateTimeOffset> At { get; } = [];

    /// <summary>What each is called: the clock, or the day where one begins.</summary>
    public string Name(DateTimeOffset at) =>
        _step >= 86400 || _step >= 3600 && at.LocalDateTime.TimeOfDay == TimeSpan.Zero ? Format.ShortDate(at) : _step < 60 ? Format.Time(at) : Format.Clock(at);

    private static List<DateTimeOffset> Times(DateTimeOffset from, DateTimeOffset until, int step)
    {
        var all = new List<DateTimeOffset>();
        // Counted from the reader's midnight, so six hours apart means 00, 06, 12 and 18 wherever they are.
        for (var day = from.LocalDateTime.Date; Midnight(day) <= until; day = day.AddDays(Math.Max(1, step / 86400)))
        {
            var next = Midnight(day.AddDays(1));
            for (var at = Midnight(day); at < next && at <= until; at = step >= 86400 ? next : at.AddSeconds(step)) if (at >= from) all.Add(at);
        }
        return all;

        static DateTimeOffset Midnight(DateTime day) => new(DateTime.SpecifyKind(day, DateTimeKind.Local));
    }

    /// <summary>
    /// The times an axis of a width names and where the middle of each stands: under its moment, but never over the end, nor
    /// further before the start than there is room. One that had to move and would now touch the next one is left out, and over
    /// many weeks each that has no room.
    /// </summary>
    /// <param name="measure">How wide a name is.</param>
    public static IReadOnlyList<(string Name, double X)> Marks(DateTimeOffset from, DateTimeOffset until, double width, Func<string, double> measure, double room = 0)
    {
        if (until <= from || width <= 0) return [];
        var length = (until - from).TotalSeconds;
        // However wide it is, eight are enough to read any moment off.
        var ticks = new TimeTicks(from, until, Math.Clamp((int)(width / 84), 2, 8));
        var all = ticks.At.Select(at =>
        {
            var name = ticks.Name(at);
            var (half, own) = (measure(name) / 2, (at - from).TotalSeconds / length * width);
            return (Name: name, Half: half, Own: own, X: Math.Max(half - room, Math.Min(own, width - half)));
        }).ToArray();
        if (all.Length == 0) return [];
        var every = Math.Max(1, (int)Math.Ceiling((all.Max(one => one.Half) * 2 + 8) / (ticks._step / length * width)));
        var kept = all.Where((_, i) => i % every == 0).ToArray();
        return [.. kept.Where((one, i) => one.X == one.Own || Apart(one, i - 1) && Apart(one, i + 1)).Select(one => (one.Name, one.X))];

        bool Apart((string Name, double Half, double Own, double X) one, int other) => other < 0 || other >= kept.Length || Math.Abs(one.X - kept[other].X) > one.Half + kept[other].Half + 8;
    }
}
