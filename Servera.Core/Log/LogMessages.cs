namespace Servera.Core.Log;

/// <summary>
/// Lines in the order they were written, and the messages they make: others may have written between two lines of one.
/// </summary>
public readonly struct LogMessages(int count, Func<int, LogLine> line)
{
    public static LogMessages Of(IReadOnlyList<LogLine> lines) => new(lines.Count, i => lines[i]);

    /// <summary>The nearest line of the same place, a step at a time back or on, and no further than what is said in one breath.</summary>
    private int? Neighbour(int at, int step)
    {
        var own = line(at);
        if (own.Place == null) return null;
        for (var i = at + step; i >= 0 && i < count; i += step)
        {
            var other = line(i);
            if ((other.At - own.At).Duration() >= TimeSpan.FromSeconds(1)) return null;
            if (other.Place == own.Place) return i;
        }
        return null;
    }

    /// <summary>Whether a message begins with a line, rather than goes on with it.</summary>
    public bool Begins(int at) => Neighbour(at, -1) is not { } before || !line(at).GoesOnFrom(line(before));

    /// <summary>Every line of the message that a line is part of, in order.</summary>
    public IReadOnlyList<int> Message(int at)
    {
        var all = new List<int> { at };
        while (!Begins(all[^1])) all.Add(Neighbour(all[^1], -1)!.Value);
        all.Reverse();
        while (Neighbour(all[^1], 1) is { } next && !Begins(next)) all.Add(next);
        return all;
    }
}
