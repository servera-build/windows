using System.Text;
using System.Text.RegularExpressions;

namespace Servera.Core.Folder;

/// <summary>
/// The .gitignore files of a folder (and .serveraignore, which is written the same), read as git reads them: the
/// last line that fits decides, "!" takes a path back, and a pattern with a slash in it counts from its own folder.
/// Git on Windows usually takes upper and lower case for the same, so a line here keeps a file back in either; the
/// server tells them apart, so "!" takes back only what is written the same.
/// </summary>
public sealed class FolderIgnore
{
    private sealed record Rule(Func<string, bool> Fits, string Base, bool Back, bool DirOnly);

    private readonly List<Rule> rules = [];

    /// <summary>Adds one file; <paramref name="at"/> is its folder. The outer ones come first. Read in NFC, as the names are.</summary>
    public void Add(string at, string content)
    {
        foreach (var raw in content.TrimStart('\uFEFF').Normalize(NormalizationForm.FormC).Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            // Spaces at the end do not count, unless the last one is written "\ ".
            while (line.EndsWith(' ') && !line.EndsWith(@"\ ", StringComparison.Ordinal)) line = line[..^1];
            if (line.Length == 0 || line[0] == '#') continue;
            var back = line[0] == '!';
            if (back || line.StartsWith(@"\#", StringComparison.Ordinal) || line.StartsWith(@"\!", StringComparison.Ordinal)) line = line[1..];
            var dirOnly = line.EndsWith('/');
            line = line.TrimEnd('/');
            if (line.Length > 0 && Read(line, anyCase: !back) is { } fits) rules.Add(new(fits, at, back, dirOnly));
        }
    }

    /// <summary>Whether the path itself is ignored; what lies above it is the caller's to ask first.</summary>
    public bool Has(string path, bool dir)
    {
        for (var i = rules.Count - 1; i >= 0; i--)
        {
            var rule = rules[i];
            if (rule.DirOnly && !dir) continue;
            var own = path;
            if (rule.Base.Length > 0)
            {
                if (!path.StartsWith(rule.Base + "/", StringComparison.Ordinal)) continue;
                own = path[(rule.Base.Length + 1)..];
            }
            if (rule.Fits(own)) return !rule.Back;
        }
        return false;
    }

    /// <summary>
    /// Most lines are a name or an ending, which are compared much faster than a pattern. None for a class git
    /// would not read either.
    /// </summary>
    private static Func<string, bool>? Read(string whole, bool anyCase)
    {
        var letters = anyCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var anchored = whole.Contains('/');
        var line = whole.StartsWith('/') ? whole[1..] : whole;
        if (!Special(line))
        {
            var below = "/" + line;
            return anchored ? path => path.Equals(line, letters) : path => path.Equals(line, letters) || path.EndsWith(below, letters);
        }
        if (!anchored && line[0] == '*' && !Special(line[1..]))
        {
            var end = line[1..];
            return path => path.EndsWith(end, letters);
        }
        try
        {
            const RegexOptions options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
            var pattern = Pattern(line, anchored);
            var exact = new Regex(pattern, options);
            if (!anyCase) return exact.IsMatch;
            // Both: "[!a]" fits "A" only where case counts.
            var loose = new Regex(pattern, options | RegexOptions.IgnoreCase);
            return path => exact.IsMatch(path) || loose.IsMatch(path);
        }
        catch (ArgumentException) { return null; }
    }

    private static bool Special(string text) => text.AsSpan().IndexOfAny(@"*?[\") >= 0;

    private static string Pattern(string line, bool anchored)
    {
        var pattern = new StringBuilder(anchored ? "^" : "^(?:.*/)?");
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var next = i + 1 < line.Length ? line[i + 1] : '\0';
            if (c == '*' && next != '*') pattern.Append("[^/]*");
            else if (c == '*')
            {
                var before = i == 0 || line[i - 1] == '/';
                i++;
                // "**/x" and "a/**/b", then "a/**"
                if (before && i + 1 < line.Length && line[i + 1] == '/') { pattern.Append("(?:.*/)?"); i++; }
                else pattern.Append(before && i + 1 == line.Length ? ".+" : "[^/]*");
            }
            else if (c == '?') pattern.Append("[^/]");
            else if (c == '[') pattern.Append(Class(line, ref i));
            else
            {
                if (c == '\\' && next != '\0') i++;
                pattern.Append(Regex.Escape(line[i].ToString()));
            }
        }
        return pattern.Append(@"\z").ToString();
    }

    /// <summary>
    /// The class that begins at <paramref name="i"/>, which is left at its end. As in git, a "]" that comes first is
    /// a letter like any other, "\" takes the next one as it is, and no class fits a slash.
    /// </summary>
    private static string Class(string line, ref int i)
    {
        var at = i + 1;
        char Next() => at < line.Length ? line[at++] : throw new ArgumentException("a class without an end", nameof(line));
        static string Letter(char c) => $"\\u{(int)c:x4}";

        var not = at < line.Length && line[at] is '!' or '^';
        if (not) at++;
        var set = new StringBuilder(not ? "[^" : "[");
        char? last = null;
        for (var first = true; ; first = false)
        {
            var c = Next();
            if (c == ']' && !first) break;
            if (c == '-' && last is { } from && at < line.Length && line[at] != ']')
            {
                var to = Next();
                if (to == '\\') to = Next();
                if (from <= to) set.Append(Letter(from)).Append('-').Append(Letter(to));
                last = null;
                continue;
            }
            if (c == '[' && at < line.Length && line[at] == ':')
            {
                var close = line.IndexOf(']', at + 1);
                if (close > at + 1 && line[close - 1] == ':')
                {
                    set.Append(Named(line[(at + 1)..(close - 1)]));
                    at = close + 1;
                    last = null;
                    continue;
                }
            }
            if (c == '\\') c = Next();
            set.Append(Letter(c));
            last = c;
        }
        i = at - 1;
        return set.Append("-[/]]").ToString();
    }

    /// <summary>What [:digit:] and the like stand for, in ASCII as in git.</summary>
    private static string Named(string name) => name switch
    {
        "alnum" => "a-zA-Z0-9",
        "alpha" => "a-zA-Z",
        "blank" => @" \t",
        "cntrl" => @"\x00-\x1f\x7f",
        "digit" => "0-9",
        "graph" => @"\x21-\x7e",
        "lower" => "a-z",
        "print" => @"\x20-\x7e",
        "punct" => @"\x21-\x2f\x3a-\x40\x5b-\x60\x7b-\x7e",
        "space" => @"\x09-\x0d\x20",
        "upper" => "A-Z",
        "xdigit" => "0-9a-fA-F",
        _ => throw new ArgumentException("no such class", nameof(name)),
    };
}
