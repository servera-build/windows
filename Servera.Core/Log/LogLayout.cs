using System.Text;
using System.Text.RegularExpressions;

namespace Servera.Core.Log;

/// <summary>A place in a log: before a letter of a line.</summary>
/// <param name="Line">The line's own number.</param>
public readonly record struct LogSpot(long Line, int At);

/// <summary>A short word that stands at the same place in every line.</summary>
/// <param name="End">Its words end at the same place, as numbers do.</param>
public sealed record LogColumn(string Id, int Letters, bool End = false);

/// <summary>How lines are drawn: what is the same for all of them.</summary>
public sealed record LogLook
{
    public IReadOnlyList<LogColumn> Columns { get; init; } = [];
    /// <summary>Off, a line is one row, cut at the end of its place.</summary>
    public bool Wraps { get; init; } = true;
    /// <summary>The most rows of one message; the whole of it is a press away.</summary>
    public int Most { get; init; } = int.MaxValue;
    public bool Fields { get; init; } = true;
    /// <summary>The words before the message stand above it, for a page as narrow as a phone.</summary>
    public bool Stacks { get; init; }
    /// <summary>Lines that are all of one day that is not today say which.</summary>
    public bool Dated { get; init; }
    /// <summary>Room at both sides.</summary>
    public double Inset { get; init; } = 20;
    public double Width { get; init; }
    /// <summary>How wide a letter is, and how high a row.</summary>
    public double Letter { get; init; }
    public double Row { get; init; }

    /// <summary>Its columns are the same ones, also in another list.</summary>
    public bool Same(LogLook other) => this with { Columns = other.Columns } == other && Columns.SequenceEqual(other.Columns);
}

/// <summary>What a line shares with the ones before it.</summary>
[Flags]
public enum LogMark
{
    None = 0,
    /// <summary>It goes on from the line right before it: a stack trace, a printed object.</summary>
    GoesOn = 1,
    /// <summary>It is an error, or part of one.</summary>
    Fails = 2,
    /// <summary>It was written in the same second, which a line a little above it says.</summary>
    SameTime = 4,
    /// <summary>It was written by the same service.</summary>
    SameService = 8,
    /// <summary>It was written at the same place, which is one replica of a service.</summary>
    SamePlace = 16,
}

/// <summary>A message as rows of letters.</summary>
/// <param name="Rows">The parts of its text, a row each.</param>
/// <param name="Named">The parts that are a field's name, or its value.</param>
/// <param name="Even">Its letters are all of one width.</param>
/// <param name="Cut">More was written than the rows hold.</param>
public sealed record LogShape(string Text, IReadOnlyList<Range> Rows, IReadOnlyList<(Range Part, bool Value)> Named, bool Even, bool Cut);

/// <summary>A line where it stands.</summary>
/// <param name="Day">The day that begins with this line, said above it.</param>
public sealed record LogItem(LogLine Line, LogShape Shape, LogMark Mark, DateTimeOffset? Day, double Y, double Height)
{
    public string Text => Shape.Text;
    public IReadOnlyList<Range> Rows => Shape.Rows;
    public double Bottom => Y + Height;
    public bool Is(LogMark mark) => (Mark & mark) != 0;
}

/// <summary>
/// Where every line of a log stands: which rows its message takes, how high it is, and what it shares with the line before it.
/// The letters are all of one width, so thousands of lines are measured by counting, and the place of each is known exactly
/// before it is drawn.
/// </summary>
/// <param name="uneven">The rows of a text with letters of another width, in the room a row has; broken anywhere where words are not kept whole.</param>
public sealed partial class LogLayout(Func<string, double, bool, IReadOnlyList<Range>> uneven)
{
    /// <summary>A second that goes on for longer is said again every so many lines, so that the time is always in sight.</summary>
    private const int Again = 8;
    /// <summary>Between the time, the columns and the text, and above the first line.</summary>
    public const double Gap = 16, Top = 8;
    /// <summary>How high the name of a day stands.</summary>
    public const double DayHeight = 40;
    /// <summary>How many lines it remembers the rows of, those that are not shown any more among them.</summary>
    private const int Known = 30_000;

    private readonly Dictionary<long, LogShape> _shapes = [];
    private readonly Dictionary<long, int> _places = [];
    private readonly List<LogItem> _items = [];
    private readonly List<double> _columns = [];
    /// <summary>How many letters a row has room for.</summary>
    private int _letters;

    public IReadOnlyList<LogItem> Items => _items;
    public double Height { get; private set; }
    public LogLook Look { get; private set; } = new();
    public double Row => Look.Row;
    /// <summary>Where the texts begin, after the time and the columns.</summary>
    public double TextX { get; private set; }
    /// <summary>Where each column begins.</summary>
    public IReadOnlyList<double> ColumnX => _columns;
    /// <summary>
    /// What stands before the message stands above it: on a narrow page where there are columns, or the time alone where large
    /// letters leave no room beside it.
    /// </summary>
    public bool Stacks { get; private set; }
    /// <summary>With large letters a column has no room beside the time and stands under it.</summary>
    public int HeadRows { get; private set; } = 1;

    /// <summary>Puts the lines in their places. What was measured before is kept as long as a row has the same room.</summary>
    public void Lay(IReadOnlyList<LogLine> lines, LogLook look)
    {
        if (!look.Same(Look)) { _shapes.Clear(); Look = look; Measure(); }
        if (_shapes.Count > Known) _shapes.Clear();
        _items.Clear();
        _places.Clear();
        var y = Top;
        // Only what is of today alone needs no day.
        var several = lines.Count > 0 && (Date(lines[0]) != Date(lines[^1]) || look.Dated && Date(lines[0]) != DateTime.Today);
        // The last line of every place so far.
        var lasts = new Dictionary<string, (LogLine Line, LogMark Mark)>();
        var (mark, ago) = lines.Count > 0 ? Marked(lines[0], null, default, 0) : default;
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, now) = (lines[i], mark);
            if (line.Place is { } place) lasts[place] = (line, now);
            var next = i + 1 < lines.Count ? lines[i + 1] : null;
            if (next != null) (mark, ago) = Marked(next, (line, now), next.Place is { } at && lasts.TryGetValue(at, out var own) ? own : (line, now), ago);
            if (!_shapes.TryGetValue(line.Id, out var shape)) _shapes[line.Id] = shape = Shaped(line);
            var heads = several && (i == 0 || Date(line) != Date(lines[i - 1]));
            // The lines of a message stand as close as one that is wrapped.
            var below = next != null && (mark & LogMark.GoesOn) != 0 ? 0 : Stacks ? 4 : 2;
            var height = (heads ? DayHeight : 0) + Above(now) + Head(now) + Math.Max(1, shape.Rows.Count) * Row + below;
            _places[line.Id] = i;
            _items.Add(new(line, shape, now, heads ? line.At : null, y, height));
            y += height;
        }
        Height = y;

        static DateTime Date(LogLine line) => line.At.LocalDateTime.Date;
    }

    private void Measure()
    {
        var (inset, letter) = (Look.Inset, Look.Letter);
        var time = inset + 8 * letter + Gap;
        var narrow = time + 12 * letter > Look.Width - inset;
        Stacks = Look.Stacks && (Look.Columns.Count > 0 || narrow);
        HeadRows = narrow && Look.Columns.Count > 0 ? 2 : 1;
        _columns.Clear();
        foreach (var column in Look.Columns)
        {
            _columns.Add(time);
            time += column.Letters * letter + Gap;
        }
        TextX = Stacks ? inset : time;
        _letters = Math.Max(8, (int)((Look.Width - inset - TextX) / letter));
    }

    /// <summary>
    /// What a program writes in one breath over several lines arrives as lines of their own: the ones that go on from the first
    /// share its red, also where another program wrote in between.
    /// </summary>
    /// <param name="own">The last line of the same place, or else the one right before.</param>
    /// <param name="ago">How many lines above the one before it its second was said.</param>
    private static (LogMark Mark, int Ago) Marked(LogLine line, (LogLine Line, LogMark Mark)? last, (LogLine Line, LogMark Mark) own, int ago)
    {
        if (last is not var (before, _)) return (line.Fails ? LogMark.Fails : LogMark.None, 0);
        var part = line.GoesOnFrom(own.Line);
        var goesOn = part && own.Line.Id == before.Id;
        var mark = goesOn ? LogMark.GoesOn : LogMark.None;
        if (line.Fails || part && (own.Mark & LogMark.Fails) != 0) mark |= LogMark.Fails;
        ago = line.At.ToUnixTimeSeconds() == before.At.ToUnixTimeSeconds() && (ago + 1 < Again || goesOn) ? ago + 1 : 0;
        if (ago > 0) mark |= LogMark.SameTime;
        if (line.Place != null && before.Place != null)
        {
            if (line.Cell("service") == before.Cell("service")) mark |= LogMark.SameService;
            if (line.Place == before.Place) mark |= LogMark.SamePlace;
        }
        return (mark, ago);
    }

    // MARK: Where things stand

    private bool HasHead(LogMark mark) => Stacks && (mark & LogMark.GoesOn) == 0
        && !((mark & LogMark.SameTime) != 0 && (Look.Columns.Count == 0 || (mark & (Look.Columns.Any(column => column.Id == "replica") ? LogMark.SamePlace : LogMark.SameService)) != 0));

    /// <summary>How high the time and the columns stand above the message, where they do.</summary>
    private double Head(LogMark mark) => HasHead(mark) ? HeadRows * Row : 0;

    private double Above(LogMark mark) => Stacks ? HasHead(mark) ? 4 : 0 : (mark & LogMark.GoesOn) != 0 ? 0 : 2;

    /// <summary>Where a line begins, under the day that is said above it.</summary>
    public static double LineY(LogItem item) => item.Y + (item.Day == null ? 0 : DayHeight);

    /// <summary>Where its time and its columns stand; null where the line says neither.</summary>
    public double? HeadY(LogItem item) => item.Is(LogMark.GoesOn) || Stacks && !HasHead(item.Mark) ? null : LineY(item) + Above(item.Mark);

    /// <summary>Where the rows of its message begin.</summary>
    public double RowsY(LogItem item) => LineY(item) + Above(item.Mark) + Head(item.Mark);

    /// <summary>Which of the lines in view it is, by its own number; null for one that is not here.</summary>
    public int? Place(long line) => _places.TryGetValue(line, out var place) ? place : null;

    private LogMessages Messages => new(_items.Count, i => _items[i].Line);

    /// <summary>Whether a message begins with a line.</summary>
    public bool Begins(int place) => Messages.Begins(place);

    /// <summary>The places of the lines of a message, by one of them; nothing where that line is not here.</summary>
    public IReadOnlyList<int> Message(long? line) => line is { } id && Place(id) is { } place ? Messages.Message(place) : [];

    /// <summary>What a message says, all of its lines as they were written.</summary>
    public string Text(IReadOnlyList<int> message) => string.Join("\r\n", message.Select(place => Look.Wraps ? _items[place].Text : Written(_items[place].Line, text => text).Text));

    /// <summary>The line at a height; the closest one above the first or below the last. Null where there is none.</summary>
    public int? At(double y)
    {
        if (_items.Count == 0) return null;
        int low = 0, high = _items.Count - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_items[middle].Bottom <= y) low = middle + 1; else high = middle;
        }
        return low;
    }

    /// <summary>The spot that is meant by a point: the closest one, also from beside the text.</summary>
    /// <param name="within">Where in a row whose letters have other widths the point is.</param>
    public LogSpot? Spot(double x, double y, Func<LogItem, Range, double, int> within)
    {
        if (At(y) is not { } place) return null;
        var item = _items[place];
        if (y < RowsY(item) || item.Rows.Count == 0) return new(item.Line.Id, 0);
        if (y >= item.Bottom) return new(item.Line.Id, item.Rows[^1].End.Value);
        var row = item.Rows[Math.Clamp((int)((y - RowsY(item)) / Row), 0, item.Rows.Count - 1)];
        int from = row.Start.Value, length = row.End.Value - from;
        var at = item.Shape.Even ? (int)Math.Round((x - TextX) / Look.Letter, MidpointRounding.AwayFromZero) : x <= TextX ? 0 : within(item, row, x - TextX);
        return new(item.Line.Id, from + Math.Clamp(at, 0, length));
    }

    /// <summary>Both ends of what is marked in the order they are read, by the places of their lines; null when a line is gone or nothing lies between.</summary>
    public ((int Place, int At) From, (int Place, int At) To)? Marked(LogSpot one, LogSpot other)
    {
        if (Place(one.Line) is not { } a || Place(other.Line) is not { } b || one == other) return null;
        return (a, one.At).CompareTo((b, other.At)) < 0 ? ((a, one.At), (b, other.At)) : ((b, other.At), (a, one.At));
    }

    /// <summary>The marked part of one line.</summary>
    public static Range? Marked(((int Place, int At) From, (int Place, int At) To)? marked, int place, int length)
    {
        if (marked is not { } all || place < all.From.Place || place > all.To.Place) return null;
        return (place == all.From.Place ? all.From.At : 0)..(place == all.To.Place ? all.To.At : length);
    }

    /// <summary>What is marked, as it is copied.</summary>
    public string Text(((int Place, int At) From, (int Place, int At) To) marked) => string.Join("\r\n", Enumerable.Range(marked.From.Place, marked.To.Place - marked.From.Place + 1)
        .Select(place => _items[place].Text[Marked(marked, place, _items[place].Text.Length)!.Value]));

    /// <summary>The rows of a line that are in sight between two heights. A line can have thousands of them.</summary>
    public Range InSight(LogItem item, double top, double bottom)
    {
        var first = Math.Clamp((int)Math.Floor((top - RowsY(item)) / Row), 0, item.Rows.Count);
        return first..Math.Clamp((int)Math.Ceiling((bottom - RowsY(item)) / Row), first, item.Rows.Count);
    }

    /// <summary>Every place of some words in a part of a text, in order. Where two of them lie over each other it is one place.</summary>
    public static IReadOnlyList<Range> Hits(string text, IReadOnlyList<string> words, Range? part = null)
    {
        var all = new List<Range>();
        foreach (var hit in words.SelectMany(word => Hits(text, word, part)).OrderBy(hit => hit.Start.Value).ThenByDescending(hit => hit.End.Value))
        {
            if (all.Count > 0 && hit.Start.Value < all[^1].End.Value) all[^1] = all[^1].Start..Math.Max(all[^1].End.Value, hit.End.Value);
            else all.Add(hit);
        }
        return all;
    }

    /// <summary>Every place of a word in a part of a text, and in what reaches into it, whatever its capitals.</summary>
    public static IEnumerable<Range> Hits(string text, string word, Range? part = null)
    {
        if (word == "") yield break;
        var (from, length) = (part ?? Range.All).GetOffsetAndLength(text.Length);
        var end = Math.Min(text.Length, from + length + word.Length - 1);
        for (var at = Math.Max(0, from - word.Length + 1); at < end && (at = text.IndexOf(word, at, end - at, StringComparison.OrdinalIgnoreCase)) >= 0; at += word.Length) yield return at..(at + word.Length);
    }

    // MARK: Rows

    /// <summary>The text of a line with its fields, and where those stand in it.</summary>
    /// <param name="shown">What is shown of something that was written.</param>
    private (string Text, IReadOnlyList<(Range, bool)> Named) Written(LogLine line, Func<string, string> shown)
    {
        var (text, named) = (shown(line.Text), new List<(Range, bool)>());
        // A line that is nothing but fields always shows them.
        if (line.Fields.Count > 0 && (Look.Fields || text == ""))
        {
            var all = new StringBuilder(text);
            foreach (var field in line.Fields)
            {
                if (all.Length > 0) all.Append("  ");
                var from = all.Length;
                named.Add((from..(from + field.Name.Length + 1), false));
                all.Append(field.Name).Append('=').Append(shown(field.Value));
                named.Add(((from + field.Name.Length + 1)..all.Length, true));
            }
            text = all.ToString();
        }
        return (text, named);
    }

    private LogShape Shaped(LogLine line)
    {
        // In one row what was written over several goes on after a space.
        var (text, named) = Written(line, text => Look.Wraps || !text.Contains('\n') ? text : Breaks().Replace(text, " "));
        var (even, most) = (IsEven(text), Look.Wraps ? Look.Most : 1);
        var (rows, cut) = even ? Wrapped(text, _letters, most, Look.Wraps) : Uneven(text, most);
        // The mark of a cut row is one letter more, and has to fit as well.
        if (cut)
        {
            int from = rows[^1].Start.Value, end = rows[^1].End.Value;
            if (even) end = Math.Min(end, from + _letters - 1);
            else if (end > from) end = from + uneven(text[from..end], (_letters - 1) * Look.Letter, false)[0].End.Value;
            rows[^1] = from..end;
        }
        return new(text, rows, named, even, cut);
    }

    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex Breaks();

    private (List<Range> Rows, bool Cut) Uneven(string text, int most)
    {
        // Only so much is measured as could be shown.
        var part = most < 1000 ? LogRecord.Cut(text, most * _letters * 4) : text;
        var rows = uneven(part, _letters * Look.Letter, Look.Wraps);
        return ([.. rows.Take(most)], rows.Count > most || part.Length < text.Length);
    }

    /// <summary>
    /// Whether the letters of a text all have the width of the font's: those of Europe's languages, and the signs programs draw
    /// tables and progress with.
    /// </summary>
    private static bool IsEven(string text)
    {
        foreach (var c in text)
        {
            if (c is not (>= ' ' and <= '~' or '\n' or >= '\u00A0' and < '\u0300' and not '\u00AD' or >= '\u0390' and < '\u0483' or >= '\u2010' and <= '\u2026' or >= '\u2500' and <= '\u259F')) return false;
        }
        return true;
    }

    /// <summary>Rows of letters that are all one wide: broken at a space, or anywhere in a word that is longer than a row.</summary>
    /// <param name="words">Off, a row ends where its room does.</param>
    private static (List<Range> Rows, bool Cut) Wrapped(string text, int letters, int most, bool words)
    {
        var rows = new List<Range>();
        for (var start = 0; ;)
        {
            var close = text.IndexOf('\n', start);
            if (close < 0) close = text.Length;
            for (var from = start; ;)
            {
                if (rows.Count == most) return (rows, true);
                if (close - from <= letters) { rows.Add(from..close); break; }
                int end = from + letters, next = end;
                // The last space that still fits. What stands before it is more than what sets the line in, and the word after
                // it is one that has room in a row.
                var space = words ? text.LastIndexOf(' ', end, letters + 1) : -1;
                if (space > from && text.AsSpan(from, space - from).ContainsAnyExcept(' '))
                {
                    var after = text.AsSpan(space + 1, close - space - 1).IndexOf(' ');
                    if ((after < 0 ? close - space - 1 : after) <= letters)
                    {
                        end = space;
                        next = space + 1;
                        while (next < close && text[next] == ' ') next++;
                    }
                }
                rows.Add(from..end);
                if (next >= close) break;
                from = next;
            }
            if (close == text.Length) return (rows, false);
            start = close + 1;
        }
    }
}
