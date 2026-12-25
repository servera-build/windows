using System.Text;
using System.Text.RegularExpressions;

namespace Servera.Core.Folder;

/// <summary>
/// The .env files of a folder. Their values stay on this PC until Deploy; what goes with the folder is their names
/// (ADR 0106, plan.NamesOnly).
/// </summary>
public static class FolderEnv
{
    private const string Quotes = "\"'`";
    private static readonly Regex Line = new(@"^(?:export\s+)?([A-Za-z_][A-Za-z0-9_.]*)\s*(?:=|:\s)\s*(.*)\z", RegexOptions.CultureInvariant);

    /// <summary>The variables of a .env file. A quoted value may go on over several lines.</summary>
    public static List<(string Name, string Value)> Read(string content)
    {
        var lines = content.TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
        var found = new List<(string, string)>();
        for (var i = 0; i < lines.Length; i++)
        {
            var match = Line.Match(lines[i].Trim());
            if (!match.Success) continue;
            var value = match.Groups[2].Value;
            if (value.Length > 0 && Quotes.Contains(value[0]) && Closing(value, 1, value[0]) < 0)
            {
                var quote = value[0];
                var more = Array.FindIndex(lines, i + 1, l => Closing(l, 0, quote) >= 0);
                if (more >= 0) { value = string.Join('\n', [value, .. lines[(i + 1)..(more + 1)]]); i = more; }
            }
            found.Add((match.Groups[1].Value, Value(value.Trim())));
        }
        return found;
    }

    /// <summary>Where the quote is that ends a value; below zero when it never does.</summary>
    private static int Closing(string text, int from, char quote)
    {
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == quote) return i;
            if (text[i] == '\\' && quote == '"') i++;
        }
        return -1;
    }

    /// <summary>A value without its quotes and without the note behind it.</summary>
    private static string Value(string text)
    {
        if (text.Length > 0 && Quotes.Contains(text[0]) && Closing(text, 1, text[0]) is >= 0 and var end)
        {
            var rest = text[(end + 1)..].Trim();
            if (rest.Length == 0 || rest[0] == '#' && !rest.Contains('\n')) return (text[0] == '"' ? Unescaped(text[1..end]) : text[1..end]).Trim();
        }
        if (text.StartsWith('#')) return "";
        var note = text.IndexOf(" #", StringComparison.Ordinal);
        return (note < 0 ? text : text[..note]).Trim();
    }

    private static string Unescaped(string text)
    {
        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length) { plain.Append(text[i]); continue; }
            var c = text[++i];
            _ = c switch
            {
                'n' => plain.Append('\n'),
                'r' => plain.Append('\r'),
                't' => plain.Append('\t'),
                '"' or '\\' or '$' or '`' => plain.Append(c),
                _ => plain.Append('\\').Append(c),
            };
        }
        return plain.ToString();
    }

    private static Regex Loose(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Which = new(@"^(?:[A-Z0-9]+_)*(?:DB|DATABASE)_(?:CONNECTION|DRIVER|TYPE|ENGINE|CLIENT|DIALECT|PROVIDER|ADAPTER|VENDOR)\z", RegexOptions.CultureInvariant);
    private static readonly Regex Engine = Loose(@"^(?:postgres.*|pg|pgsql|.*\.postgresql.*|cockroachdb|mysql.*|.*\.mysql|mariadb.*|mongo.*|sqlite.*|better-sqlite3?|.*\.sqlite3|turso|libsql|redis|valkey)\z");
    /// <summary>The name of a kind of database, and not an address with a password in it.</summary>
    private static readonly Regex Word = new(@"^[A-Za-z0-9_.+-]+\z", RegexOptions.CultureInvariant);
    private static readonly Regex Here = Loose(@"^(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[?::1\]?|host\.docker\.internal)(?::[0-9]+)?\z");
    private static readonly Regex Plain = Loose(@"^(?:true|false|yes|no|on|off|[01]|development|production|staging|test|local|debug|info|warn(?:ing)?|error)\z");
    private static readonly Regex Hides = Loose(@"passw|passphrase|secret|token|credential|private|dsn|(?:^|_)pass\z|(?:^|_)pwd\z|(?:^|_)keys?\z|api_?key");
    private static readonly Regex Shown = Loose(@"(?:public|publishable|site)_?key|key_?id\z|anon_key");
    private static readonly Regex Page = Loose(@"^https?://(?:localhost|127\.0\.0\.1|0\.0\.0\.0)(?::[0-9]+)?(?:/[A-Za-z0-9_./-]*)?\z");
    private static readonly Regex Port = new(@"(?:^|_)PORT\z", RegexOptions.CultureInvariant);
    private static readonly Regex Number = new(@"^[0-9]{2,5}\z", RegexOptions.CultureInvariant);
    private static readonly Regex DatabaseFile = Loose(@"^file:|^sqlite|\.(?:db|sqlite3?)\z|^:memory:\z");
    private static readonly Regex FileStart = Loose(@"^(?:sqlite[a-z0-9+.-]*|file)://");
    private static readonly Regex Scheme = Loose(@"^[a-z][a-z0-9+.-]*://");
    private static readonly Regex Near = Loose(@"^[a-z][a-z0-9+.-]*://(?:[^/@\s]*@)?(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1\]|host\.docker\.internal|[a-z0-9_-]+|10\.[0-9.]+|192\.168\.[0-9.]+)(?::[0-9]+)?(?:[/?#]\S*)?\z");

    /// <summary>
    /// All that leaves this PC of a .env before Deploy: the names in it, and of the values only what cannot be a
    /// secret and decides the plan: a switch, a port, an address of the computer it runs on, the path of a database
    /// file, what kind of database an address is for.
    /// </summary>
    public static string NamesOnly(string content) => string.Concat(Read(content).Select(v => $"{v.Name}={Told(v.Name, v.Value)}\n"));

    private static string Told(string name, string value)
    {
        if (value.Length == 0 || Which.IsMatch(name) && Word.IsMatch(value) && Engine.IsMatch(value) || Here.IsMatch(value)) return value;
        if (Plain.IsMatch(value) && (!Hides.IsMatch(name) || Shown.IsMatch(name)) || Page.IsMatch(value) || Port.IsMatch(name) && Number.IsMatch(value)) return value;
        // The path of a database file, without what is written behind it: a token may be. With a ";", a "=" or
        // more than one line it is a connection string or the like, which may have a password in it.
        var path = value.Split('?')[0];
        var rest = FileStart.Replace(path, "");
        if (DatabaseFile.IsMatch(path) && !path.Any(c => c is ';' or '=' || char.IsControl(c)) && !rest.Contains("://", StringComparison.Ordinal) && !rest.Contains('@')) return path;
        var scheme = Scheme.Match(value).Value;
        if (scheme.Length > 0 && !scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return scheme + (Near.IsMatch(value) ? "localhost" : "");
        return "[kept]";
    }
}
