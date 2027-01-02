using System.Globalization;

namespace Servera.Core;

/// <summary>Numbers as every Servera app writes them; <c>shared/words.json</c> has the cases.</summary>
public static class Format
{
    /// <summary>Nobody can say.</summary>
    public const string Unknown = "—";
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    /// <summary>A size, in steps of 1024: "512 B", "3.5 MB", "65 MB".</summary>
    public static string Bytes(double n)
    {
        if (!double.IsFinite(n)) return Unknown;
        var value = n;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1) { value /= 1024; unit++; }
        // 1023.99 MB is a GB when it is written.
        if (Trim(value) == "1024" && unit < Units.Length - 1) { value = 1; unit++; }
        return unit == 0 ? $"{Whole(value)} B" : $"{Trim(value)} {Units[unit]}";
    }

    /// <summary>"3.4%", "&lt;0.1%".</summary>
    public static string Percent(double n) => !double.IsFinite(n) ? Unknown : n is > 0 and < 0.1 ? "<0.1%" : $"{Trim(n)}%";

    /// <summary>How many a minute: "12/min", "0.4/min", "&lt;0.1/min".</summary>
    public static string PerMinute(double n) =>
        !double.IsFinite(n) ? Unknown : n is > 0 and < 0.1 ? "<0.1/min" : $"{(n < 10 ? Trim(n) : Count((long)Math.Round(n, MidpointRounding.AwayFromZero)))}/min";

    /// <summary>A response time, from milliseconds: "240 ms", "1.3 s".</summary>
    public static string Latency(double ms) =>
        !double.IsFinite(ms) ? Unknown : ms is > 0 and < 1 ? "<1 ms" : Math.Round(ms, MidpointRounding.AwayFromZero) < 1000 ? $"{Whole(ms)} ms" : $"{Trim(ms / 1000)} s";

    /// <summary>How long something took, in at most two units: "0.4 s", "2 min 5 s", "1 hr 3 min", "85 days".</summary>
    public static string Duration(TimeSpan took)
    {
        if (took < TimeSpan.Zero) return Unknown;
        if (took.TotalSeconds < 10) return $"{Trim(Math.Floor(took.TotalSeconds * 10 + 0.000001) / 10)} s";
        if (took.TotalMinutes < 1) return $"{took.Seconds} s";
        if (took.TotalHours < 1) return Two(took.Minutes, "min", took.Seconds, "s");
        return took.TotalDays < 1 ? Two(took.Hours, "hr", took.Minutes, "min") : Plural((long)took.TotalDays, "day");

        static string Two(int a, string one, int b, string other) => b > 0 ? $"{a} {one} {b} {other}" : $"{a} {one}";
    }

    /// <summary>What is still under way: "0:07", "12:30", "1:02:03".</summary>
    public static string Stopwatch(TimeSpan since)
    {
        if (since < TimeSpan.Zero) since = TimeSpan.Zero;
        return since.TotalHours >= 1 ? $"{(int)since.TotalHours}:{since:mm\\:ss}" : $"{since.Minutes}:{since:ss}";
    }

    /// <summary>"1 instance", "3 instances".</summary>
    public static string Plural(long n, string one) => $"{Count(n)} {one}{(n == 1 ? "" : "s")}";

    /// <summary>"1,234".</summary>
    public static string Count(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>How long ago, rounded down: "48 min ago", "yesterday"; after a month the date. A time ahead is "in 3 hr".</summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var past = now - at;
        if (past < TimeSpan.FromSeconds(-30)) return Ahead(-past, at);
        if (past < TimeSpan.FromMinutes(1)) return "just now";
        if (past < TimeSpan.FromHours(1)) return $"{(int)past.TotalMinutes} min ago";
        if (past < TimeSpan.FromDays(1)) return $"{(int)past.TotalHours} hr ago";
        if (past < TimeSpan.FromDays(2)) return "yesterday";
        return past < TimeSpan.FromDays(30) ? $"{(int)past.TotalDays} days ago" : Date(at);
    }

    private static string Ahead(TimeSpan left, DateTimeOffset at)
    {
        if (left < TimeSpan.FromHours(1)) return $"in {Math.Max(1, Round(left.TotalMinutes))} min";
        if (left < TimeSpan.FromDays(1)) return $"in {Round(left.TotalHours)} hr";
        if (left < TimeSpan.FromDays(1.5)) return "tomorrow";
        return left < TimeSpan.FromDays(30) ? $"in {Round(left.TotalDays)} days" : Date(at);

        static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    /// <summary>"4 Mar 2026".</summary>
    public static string Date(DateTimeOffset at) => at.LocalDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>"4 Mar".</summary>
    public static string ShortDate(DateTimeOffset at) => at.LocalDateTime.ToString("d MMM", CultureInfo.InvariantCulture);

    /// <summary>A day as a heading: "Today", "Yesterday", "20 Dec", and with its year when that is another one.</summary>
    public static string Day(DateTimeOffset at, DateTimeOffset now)
    {
        System.DateTime then = at.LocalDateTime.Date, today = now.LocalDateTime.Date;
        return then == today ? "Today" : then == today.AddDays(-1) ? "Yesterday" : then.Year == today.Year ? ShortDate(at) : Date(at);
    }

    /// <summary>"14:02".</summary>
    public static string Clock(DateTimeOffset at) => at.LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"14:02:09".</summary>
    public static string Time(DateTimeOffset at) => at.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>A day and a time without the year: "4 Mar, 17:05".</summary>
    public static string DayTime(DateTimeOffset at) => $"{ShortDate(at)}, {Clock(at)}";

    /// <summary>"16 Dec 2026, 11:40:25".</summary>
    public static string DateTime(DateTimeOffset at) => $"{Date(at)}, {Time(at)}";

    /// <summary>
    /// When something happened, after what happened: "at 14:02", "yesterday around 14:02", "on 12 December at 14:02". A line
    /// never breaks before the time.
    /// </summary>
    public static string At(DateTimeOffset at, DateTimeOffset now, bool about = false)
    {
        System.DateTime then = at.LocalDateTime, today = now.LocalDateTime.Date;
        var clock = $"{(about ? "around" : "at")}\u00A0{Clock(at)}";
        if (then.Date == today) return clock;
        if (then.Date == today.AddDays(-1)) return $"yesterday {clock}";
        return $"on {then.ToString(then.Year == today.Year ? "d MMMM" : "d MMMM yyyy", CultureInfo.InvariantCulture)} {clock}";
    }

    /// <summary>One decimal below ten, and none that is a zero.</summary>
    private static string Trim(double value)
    {
        var tenths = Math.Round(value * 10, MidpointRounding.AwayFromZero) / 10;
        return tenths >= 10
            ? Whole(value)
            : tenths.ToString("0.#", CultureInfo.InvariantCulture);
    }

    private static string Whole(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>A name as Windows lets a file have it.</summary>
    public static string FileName(string name) => string.Concat(name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c) ? '-' : c)).TrimEnd('.', ' ');
}
