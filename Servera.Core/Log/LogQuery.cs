using System.Text.RegularExpressions;

namespace Servera.Core.Log;

/// <summary>Something a search can go on with.</summary>
/// <param name="Whole">Complete as it stands: choosing it searches. A tag without its value goes on to its values.</param>
public sealed record LogOffer(string Text, bool Whole);

/// <summary>What a search can name. It is asked for only once something is offered.</summary>
/// <param name="Services">None where there is only one.</param>
/// <param name="Fields">The fields of recent structured lines.</param>
/// <param name="Values">The values a field, or a tag, was seen with.</param>
public sealed record LogVocabulary(IReadOnlyList<string> Services, Func<IReadOnlyList<string>> Fields, Func<string, IReadOnlyList<string>> Values);

/// <summary>
/// The search of the logs, on this side of the server: words, "phrases" and <c>@field:value</c>, all of which must fit;
/// <c>OR</c> between two ways, <c>-</c> before what must not be.
/// </summary>
public static partial class LogQuery
{
    private static readonly string[] Levels = ["error", "warn", "info", "debug"], Tags = ["service", "level", "deployment", "replica"];

    /// <summary>What stands between spaces, a phrase in quotes counting as one.</summary>
    public static IReadOnlyList<string> Tokens(string q) => [.. Token().Matches(q).Select(one => one.Value)];

    /// <summary>The ways of a search, one between each OR and the next: a line fits where all of one does.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Ways(string q)
    {
        var ways = new List<List<string>> { new() };
        foreach (var one in Tokens(q)) if (one.Equals("or", StringComparison.OrdinalIgnoreCase)) ways.Add([]); else ways[^1].Add(one);
        return [.. ways.Where((way, i) => way.Count > 0 || i == 0)];
    }

    /// <summary>The words a search looks for in the messages, to mark them where they are.</summary>
    public static IReadOnlyList<string> Words(string q) => [.. Tokens(q)
        .Where(one => !one.StartsWith('@') && (one == "-" || !one.StartsWith('-')) && one.ToLowerInvariant() is not ("and" or "or"))
        .SelectMany(one => one.Replace("\"", "").Split('*', StringSplitOptions.RemoveEmptyEntries)).Distinct().OrderByDescending(one => one.Length)];

    /// <summary>A value as a filter can hold it: the start of a long one, * where a quote stands or a line ends.</summary>
    public static string Filter(string name, string value, bool not = false)
    {
        var held = Unheld().Replace(value, "*");
        if (held.Length > 80) held = LogRecord.Cut(held, 80) + "*";
        return $"{(not ? "-" : "")}@{name}:{(held.Any(char.IsWhiteSpace) ? $"\"{held}\"" : held)}";
    }

    /// <summary>The search with one more condition; between the ways of an OR it belongs to each of them.</summary>
    public static string Narrowed(string q, string filter) => string.Join(" OR ", Ways(q).Select(way => string.Join(' ', way.Contains(filter) ? way : way.Append(filter))));

    // MARK: While it is written

    /// <summary>The word at the end of the field, which is the one being written.</summary>
    public static string LastWord(string text)
    {
        var (quoted, from) = (false, 0);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') quoted = !quoted;
            if (!quoted && char.IsWhiteSpace(text[i])) from = i + 1;
        }
        return text[from..];
    }

    /// <summary>
    /// Whether a search can be tried as it stands, or its last word is still being written: a tag, or the beginning of a value
    /// it has.
    /// </summary>
    public static bool Readable(string text, LogVocabulary? known = null)
    {
        var word = LastWord(text);
        if (word.Count(c => c == '"') % 2 == 1 || word == "-" || Tag().IsMatch(word)) return false;
        if (known == null || Valued().Match(word) is not { Success: true } said) return true;
        var (part, values) = (said.Groups[2].Value.Replace("\"", ""), Values(said.Groups[1].Value, known));
        return values.Contains(part) || !values.Any(value => Starts(value, part));
    }

    public static IReadOnlyList<LogOffer> Offers(string text, LogVocabulary known)
    {
        var word = LastWord(text);
        var not = word.StartsWith('-');
        var bare = not ? word[1..] : word;
        var fields = known.Fields().Where(one => !Tags.Contains(one)).ToArray();
        var names = Tags.Where(one => one != "service" || known.Services.Count > 0).Concat(fields);
        LogOffer Named(string name) => new($"{(not ? "-" : "")}@{name}:", false);
        IEnumerable<LogOffer> Those(string name, IEnumerable<string> values, string part) => values.Where(value => Starts(value, part)).Select(value => new LogOffer(Filter(name, value, not), true));

        if (bare.StartsWith('@'))
        {
            var colon = bare.IndexOf(':');
            if (colon <= 1) return [.. names.Where(one => Starts(one, bare[1..])).Select(Named)];
            var (name, part) = (bare[1..colon], bare[(colon + 1)..].Replace("\"", ""));
            return [.. Those(name, Values(name, known).Where(value => value != part), part).Take(50)];
        }
        if (bare == "") return [.. string.IsNullOrWhiteSpace(text) ? [new("@level:error", true)] : Array.Empty<LogOffer>(), .. names.Select(Named)];
        if (bare.Length < 2 || bare.Contains('"')) return [];
        // A plain word may be the name of something: the search it probably means, below the one it is.
        return [.. Those("level", Levels, bare).Concat(Those("service", known.Services, bare)).Concat(fields.Where(one => Starts(one, bare)).Select(Named)).Take(6)];
    }

    /// <summary>The text of the field once an offer is taken in place of the word being written.</summary>
    public static string Taken(string text, LogOffer offer) => text[..^LastWord(text).Length] + offer.Text + (offer.Whole ? " " : "");

    private static bool Starts(string text, string with) => text.StartsWith(with, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> Values(string name, LogVocabulary known) => name switch { "service" => known.Services, "level" => Levels, _ => known.Values(name) };

    // MARK: What the lines at hand have

    /// <summary>The fields of some lines.</summary>
    public static IReadOnlyList<string> FieldsOf(IEnumerable<LogRecord> lines) => [.. lines.SelectMany(line => line.Attributes.Select(one => one.Name)).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>The values a field, or a tag, has in some lines, the ones used last first.</summary>
    public static IReadOnlyList<string> ValuesOf(IReadOnlyList<LogRecord> lines, string name) =>
        [.. lines.Reverse().Select(line => line.Value(name)).OfType<string>().Where(value => value.Length is > 0 and <= 200).Distinct().Take(50)];

    [GeneratedRegex("""(?:[^\s"]|"[^"]*"?)+""")]
    private static partial Regex Token();

    [GeneratedRegex("""["\r\n]+""")]
    private static partial Regex Unheld();

    [GeneratedRegex(@"^-?@[^:]*:?\z")]
    private static partial Regex Tag();

    [GeneratedRegex(@"^-?@([^:]+):(.+)\z")]
    private static partial Regex Valued();
}
