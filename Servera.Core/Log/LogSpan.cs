using System.Globalization;
using System.Text.RegularExpressions;

namespace Servera.Core.Log;

/// <summary>What a log or its histogram covers: a span back from now ("6h"), or from one time to another.</summary>
public sealed partial record LogSpan(string From, string? Until = null)
{
    public LogSpan(DateTimeOffset from, DateTimeOffset until) : this(Text(from), Text(until)) { }

    /// <summary>The spans the range control offers.</summary>
    private static readonly (LogSpan Span, string Name)[] Presets = [(new("1h"), "Last hour"), (new("6h"), "Last 6 hours"), (new("24h"), "Last 24 hours"), (new("168h"), "Last 7 days")];

    /// <summary>The span an address asks for; null when it cannot be read.</summary>
    public static LogSpan? Of(string? from, string? until)
    {
        if (from is not { Length: > 0 }) return null;
        if (from.EndsWith('d') && int.TryParse(from[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var days)) from = $"{days * 24L}h";
        var span = new LogSpan(from);
        if (span.Back != null) return span;
        return LogText.Moment(from) is not { } at ? null : LogText.Moment(until) > at ? span with { Until = until } : span;
    }

    public static string Text(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>How long a span back from now is.</summary>
    public TimeSpan? Back
    {
        get
        {
            if (Short().Match(From) is not { Success: true } said || !int.TryParse(said.Groups[1].Value, CultureInfo.InvariantCulture, out var n)) return null;
            return TimeSpan.FromSeconds(n * (said.Groups[2].Value switch { "s" => 1.0, "m" => 60, _ => 3600 }));
        }
    }

    public DateTimeOffset? End => LogText.Moment(Until);

    public DateTimeOffset Start(DateTimeOffset now) => Back is { } back ? now - back : LogText.Moment(From) ?? now;

    public bool Covers(DateTimeOffset at, DateTimeOffset now) => at >= Start(now) && (End is not { } end || at < end);

    /// <summary>What a menu of spans lists: the usual ones, and the one shown when it reaches back otherwise.</summary>
    public IReadOnlyList<(LogSpan Span, string Name)> Offered =>
        Back == null || Presets.Any(one => one.Span.Back == Back) ? Presets : [.. Presets.Append((this, Name(default))).OrderBy(one => one.Item1.Back)];

    /// <summary>What a span is called on its control: "Last hour", "14:02 – 14:31", "20 Dec, 23:50 – 21 Dec, 00:10".</summary>
    public string Name(DateTimeOffset now)
    {
        if (Back is { } back)
        {
            if (Presets.FirstOrDefault(one => one.Span.Back == back).Name is { } usual) return usual;
            var long_ = (long)back.TotalSeconds;
            // 720h is 30 days.
            var (n, word) = long_ >= 86400 && long_ % 86400 == 0 ? (long_ / 86400, "day") : long_ >= 3600 && long_ % 3600 == 0 ? (long_ / 3600, "hour") : long_ >= 60 && long_ % 60 == 0 ? (long_ / 60, "minute") : (long_, "second");
            return n == 1 ? $"Last {word}" : $"Last {n} {word}s";
        }
        var start = Start(now);
        var seconds = Uneven(start) || End is { } at && Uneven(at);
        var begins = Day(start) == Day(now) ? Clock(start) : Dated(start);
        if (End is not { } end) return $"Since {begins}";
        // What ends at midnight ends with the day before; whole days are their dates.
        var closes = Midnight(end);
        var last = closes ? end.AddSeconds(-1) : end;
        var ends = closes ? seconds ? "24:00:00" : "24:00" : Clock(end);
        var same = Day(start) == Day(last);
        if (Midnight(start) && closes) return same ? Format.ShortDate(start) : $"{Format.ShortDate(start)} – {Format.ShortDate(last)}";
        return same ? $"{begins} – {ends}" : $"{Dated(start)} – {Format.ShortDate(last)}, {ends}";

        string Clock(DateTimeOffset at) => seconds ? Format.Time(at) : Format.Clock(at);
        string Dated(DateTimeOffset at) => $"{Format.ShortDate(at)}, {Clock(at)}";
        static bool Uneven(DateTimeOffset at) => at.ToUnixTimeSeconds() % 60 != 0;
        static bool Midnight(DateTimeOffset at) => at.LocalDateTime.TimeOfDay < TimeSpan.FromSeconds(1);
        static DateTime Day(DateTimeOffset at) => at.LocalDateTime.Date;
    }

    // MARK: A time that is typed

    /// <summary>The time a person typed, "9:05", "0905" or "9", as minutes of the day; null when it is none.</summary>
    public static int? Clock(string text)
    {
        if (Typed().Match(text.Trim()) is not { Success: true } said) return null;
        var hour = int.Parse(said.Groups[1].Value, CultureInfo.InvariantCulture);
        var minute = said.Groups[2].Success ? int.Parse(said.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        return minute > 59 || hour > 24 || hour == 24 && minute > 0 ? null : hour * 60 + minute;
    }

    /// <summary>A minute of a day. 24:00 is the next day's first.</summary>
    public static DateTimeOffset At(int minute, DateTime day) => new(DateTime.SpecifyKind(day.Date.AddMinutes(minute), DateTimeKind.Local));

    [GeneratedRegex(@"^(\d{1,9})([smh])\z")]
    private static partial Regex Short();

    [GeneratedRegex(@"^(\d{1,2})(?:[:.\s]?(\d{2}))?\z")]
    private static partial Regex Typed();
}
