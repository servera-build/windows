using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Servera.Core.Log;

/// <summary>Something known about a request.</summary>
/// <param name="Like">The word that finds others like it, where there is one.</param>
public sealed record RequestFact(string Name, string Value, string? Like = null);

/// <summary>What was asked through a domain of a service, and how it was answered, as the edge remembers it.</summary>
/// <param name="Key">Short, and the same whenever it is read again: an address names it.</param>
/// <param name="Json">As the edge told it.</param>
public sealed partial record EdgeRequest(
    string Key, DateTimeOffset At, string Method, string Host, string Path, int Status, double DurationMs, double? Bytes,
    string ClientIp, string UserAgent, string Protocol, string Id, string Node, JsonElement Json)
{
    /// <summary>What it is asked by and answered with stands before its path, at the same place in every line.</summary>
    public static readonly IReadOnlyList<LogColumn> Columns = [new("method", 7), new("status", 3), new("took", 6, End: true)];

    /// <summary>The requests of an answer, in its order. One that says neither when it was nor how it went is none.</summary>
    public static IReadOnlyList<EdgeRequest> Of(JsonElement answer)
    {
        if (!answer.TryGetProperty("entries", out var all) || all.ValueKind != JsonValueKind.Array) return [];
        var (found, times) = (new List<EdgeRequest>(), new Dictionary<string, int>());
        foreach (var one in all.EnumerateArray())
        {
            string Text(string name) => one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            double? Number(string name) => one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
            if (LogText.Moment(Text("ts")) is not { } at || Number("status") is not { } status) continue;
            // The edge gives it no number of its own: one is told from another by all that is known about it, in the dashboard's
            // order, so that an address means the same one there.
            var print = string.Join(' ', ((string[])["ts", "node", "method", "host", "path", "status", "durationMs", "clientIp"])
                .Select(name => one.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? LogRecord.Plain(value) : ""));
            var n = times.GetValueOrDefault(print);
            times[print] = n + 1;
            // On its own, so that one that is kept does not keep the whole answer.
            found.Add(new(Short(n > 0 ? $"{print} {n}" : print), at, Text("method"), Text("host"), Text("path"), (int)status, Number("durationMs") ?? 0, Number("bytes"),
                Text("clientIp"), Text("userAgent"), Text("proto"), Text("requestId"), Text("node"), one.Clone()));
        }
        return found;
    }

    /// <summary>A text as a few letters (cyrb53), as the dashboard makes them: of the thousands that are kept no two are the same.</summary>
    public static string Short(string text)
    {
        unchecked
        {
            var (a, b) = (0xDEADBEEF, 0x41C6CE57u);
            foreach (var c in text) (a, b) = ((a ^ c) * 2654435761, (b ^ c) * 1597334677);
            a = ((a ^ (a >> 16)) * 2246822507) ^ ((b ^ (b >> 13)) * 3266489909);
            b = ((b ^ (b >> 16)) * 2246822507) ^ ((a ^ (a >> 13)) * 3266489909);
            var number = ((ulong)(b & 0x1FFFFF) << 32) | a;
            var letters = "";
            do { letters = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(number % 36)] + letters; number /= 36; } while (number > 0);
            return letters;
        }
    }

    /// <summary>As the log shows it, by the number it has there.</summary>
    public LogLine Line(long id) => new(id, At, Path, Status >= 500) { Cells = [("method", Method), ("status", $"{Status}"), ("took", Format.Latency(DurationMs))] };

    /// <summary>What was asked, as it is copied: "GET https://shop.example.com/v1/orders".</summary>
    public string Address => $"{Method} https://{Host}{Path}";

    /// <summary>When its service can have written about it: it is told of when it is answered, so that came before.</summary>
    public LogSpan Span => new(At - TimeSpan.FromMilliseconds(DurationMs + 1000), At + TimeSpan.FromSeconds(1));

    /// <summary>All that is known about it, by name.</summary>
    public IReadOnlyList<RequestFact> Facts
    {
        get
        {
            static string Quoted(string value) => value.Any(char.IsWhiteSpace) ? $"\"{value}\"" : value;
            return [.. ((RequestFact[])
            [
                new("Status", $"{Status}", $"{Status}"), new("Duration", Format.Latency(DurationMs)), new("Size", Format.Bytes(Bytes ?? double.NaN)), new("Domain", Host, Host), new("IP", ClientIp, ClientIp),
                new("User agent", UserAgent, Quoted(UserAgent)), new("Protocol", Protocol), new("Request ID", Id, Id), new("Server", Node, Quoted(Node)),
            ]).Where(one => one.Value != "")];
        }
    }

    // MARK: The search

    /// <summary>
    /// Whether a request fits a search: every word of it stands in the method, address, status, person or program. 5xx is a class
    /// of statuses, and a word after - must not be there.
    /// </summary>
    public static Func<EdgeRequest, bool> Matcher(string q)
    {
        var tests = LogQuery.Tokens(q).Select(Test).ToArray();
        return one => tests.All(test => test(one));

        static Func<EdgeRequest, bool> Test(string token)
        {
            var not = token.Length > 1 && token[0] == '-';
            var word = (not ? token[1..] : token).Replace("\"", "");
            int? kind = Class(word) ? word[0] - '0' : null;
            int? status = Code().IsMatch(word) ? int.Parse(word, CultureInfo.InvariantCulture) : null;
            return one => (kind is { } wanted ? one.Status / 100 == wanted
                : one.Status == status || new[] { one.Method, one.Host + one.Path, one.ClientIp, one.UserAgent, one.Id, one.Node }.Any(said => said.Contains(word, StringComparison.OrdinalIgnoreCase))) != not;
        }
    }

    /// <summary>Whether a word means a class of statuses: "5xx".</summary>
    public static bool Class(string word) => Kind().IsMatch(word);

    /// <summary>The words of a search that can stand in a path, to mark them there.</summary>
    public static IReadOnlyList<string> Words(string q) => [.. LogQuery.Words(q).Where(one => !Class(one))];

    [GeneratedRegex(@"^[1-5][xX]{2}\z")]
    private static partial Regex Kind();

    [GeneratedRegex(@"^[1-5]\d\d\z")]
    private static partial Regex Code();
}
