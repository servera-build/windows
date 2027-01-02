using System.Globalization;
using System.Text.RegularExpressions;

namespace Servera.Core.Log;

/// <summary>What every line of a log needs before it is shown.</summary>
public static partial class LogText
{
    /// <summary>Without the colours a terminal would show, and without what moves its cursor.</summary>
    public static string Plain(string text) => text.AsSpan().ContainsAny('\x1b', '\r') ? Escapes().Replace(text, "").Replace("\r", "") : text;

    /// <summary>A moment as programs and servers write it: "2026-12-22T03:18:43.934570Z". Without a zone it is told as UTC.</summary>
    public static DateTimeOffset? Moment(string? text) =>
        text != null && Written().IsMatch(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    /// <summary>
    /// Whether a time a program wrote is the one the line has already: to the second or two it takes to arrive, in any time zone,
    /// since most programs do not say which one they mean.
    /// </summary>
    public static bool SameMoment(DateTimeOffset written, DateTimeOffset at)
    {
        var (apart, quarter) = ((written - at).Duration().TotalSeconds, 900.0);
        if (apart > 14 * 3600 + 2) return false;
        var off = apart % quarter;
        return off <= 2 || quarter - off <= 2;
    }

    /// <summary>The message without the time it begins with, when that says what the line's own time says.</summary>
    public static string WithoutStamp(string text, DateTimeOffset at)
    {
        if (text == "" || text[0] != '[' && !char.IsAsciiDigit(text[0]) || Stamp().Match(text) is not { Success: true } said) return text;
        string Part(int i) => said.Groups[i].Value;
        var written = Moment($"{Part(1)}-{Part(2)}-{Part(3)}T{Part(4)}{(said.Groups[5].Success ? $".{Part(5)}" : "")}Z");
        return written is { } time && SameMoment(time, at) && said.Length < text.Length ? text[said.Length..] : text;
    }

    /// <summary>A moment to the thousandth of a second, as its line says it once open: "22 Dec 2026, 03:18:43.934".</summary>
    public static string Exact(DateTimeOffset at) => $"{Format.DateTime(at)}.{at.LocalDateTime.ToString("fff", CultureInfo.InvariantCulture)}";

    /// <summary>What a program sends a terminal for its colours.</summary>
    [GeneratedRegex(@"\x1b\[[0-9;?]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)?|\x1b[@-Z\\-_]")]
    private static partial Regex Escapes();

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d[T ]\d\d:\d\d:\d\d(?:\.\d+)?(?:Z|[+-]\d\d:\d\d)?\z")]
    private static partial Regex Written();

    [GeneratedRegex(@"^\[?(\d{4})[-/](\d\d)[-/](\d\d)[T ](\d\d:\d\d:\d\d)(?:[.,](\d{1,9}))?\s*(?:Z|UTC|GMT|[+-]\d\d:?\d\d)?\]?\s+")]
    private static partial Regex Stamp();
}
