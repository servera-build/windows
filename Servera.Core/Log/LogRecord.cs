using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Servera.Core.Log;

/// <summary>One thing a line says, by name.</summary>
/// <param name="Asked">The search can ask for it: a field of the line itself, not one inside another.</param>
public sealed record LogFact(string Name, string Value, bool Asked);

/// <summary>A line as the installation keeps it.</summary>
/// <param name="Ts">The moment as it was given: the place of the line in the log is told by all of its digits.</param>
/// <param name="Attributes">The fields it was written with, in their order and as they were written.</param>
public sealed record LogRecord(
    long Id, string Ts, DateTimeOffset At, Guid? Service, string ServiceName, string Deployment, string Replica, string Stream, string Level, string Message,
    IReadOnlyList<(string Name, JsonElement Value)> Attributes)
{
    /// <summary>Fields every line of a logger has and nobody reads: its process, its container, its format.</summary>
    private static bool Routine(string name) => name is "pid" or "hostname" or "v";

    /// <summary>The line's place in the log, for what comes before or after it.</summary>
    public string Cursor(int step = 0) => $"{Ts}_{Id + step}";

    /// <summary>One entry of an answer; null for one that says neither which it is nor when it was.</summary>
    public static LogRecord? Of(JsonElement one)
    {
        string? Text(string name) => one.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (!one.TryGetProperty("id", out var number) || !number.TryGetInt64(out var id) || Text("ts") is not { } ts || LogText.Moment(ts) is not { } at) return null;
        // On its own, so that a line that is kept does not keep the whole answer.
        var fields = one.TryGetProperty("attributes", out var all) && all.ValueKind == JsonValueKind.Object ? all.Clone().EnumerateObject().Select(field => (field.Name, field.Value)).ToArray() : [];
        return new(id, ts, at, Guid.TryParse(Text("serviceId"), out var service) ? service : null, Text("service") ?? "", Text("deploymentId") ?? "", Text("replica") ?? "",
            Text("stream") ?? "stdout", Text("level") ?? "info", Text("message") ?? "", fields);
    }

    /// <summary>What it has under a name the search knows: a tag, or a field that is one value.</summary>
    public string? Value(string name) => name switch
    {
        "service" => ServiceName,
        "level" => Level,
        "deployment" => Deployment,
        "replica" => Replica,
        "stream" => Stream,
        _ => Attributes.FirstOrDefault(one => one.Name == name).Value is { ValueKind: JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } value ? Plain(value) : null,
    };

    // MARK: As it is read

    /// <summary>As every log of the app shows it: without colour codes, and without what it only repeats.</summary>
    public LogLine Line
    {
        get
        {
            var shown = Attributes.Where(one => !Routine(one.Name) && !ToldByTime(one)).Select(one => new LogField(one.Name, Brief(one.Value))).ToArray();
            var text = LogText.Plain(Message);
            // One space before a line is a habit of some programs, not a place in what came before it.
            if (text.StartsWith('\n')) text = text.TrimStart('\n');
            else if (text.StartsWith(' ') && !text.StartsWith("  ", StringComparison.Ordinal)) text = text[1..];
            text = LogText.WithoutStamp(text.TrimEnd(), At);
            // A JSON line without a message is its fields, which follow anyway.
            if (shown.Length > 0 && text.StartsWith('{') && text.EndsWith('}')) text = "";
            var place = Replica != "" ? Replica : Service?.ToString();
            return new(Id, At, text.Replace("\t", "    "), Level == "error")
            {
                Fields = shown,
                Cells = [("service", ServiceName), ("replica", Name(Replica))],
                // What a program prints and what it warns of arrive mixed: neither goes on from the other.
                Place = place != null && Stream == "stderr" ? $"{place} stderr" : place,
            };
        }
    }

    /// <summary>A replica as people count them: the first is #1.</summary>
    public static string Name(string replica) =>
        int.TryParse(replica[(replica.LastIndexOf('-') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? $"#{number + 1}" : replica;

    private bool ToldByTime((string Name, JsonElement Value) field)
    {
        if (field.Name.TrimStart('@').ToLowerInvariant() is not ("time" or "timestamp" or "ts" or "datetime")) return false;
        if (field.Value.ValueKind == JsonValueKind.Number)
        {
            // Seconds or their thousandths; a number that is no time at all is none.
            var n = field.Value.GetDouble();
            return n is > 0 and < 1e14 && LogText.SameMoment(DateTimeOffset.UnixEpoch.AddSeconds(n < 1e11 ? n : n / 1000), At);
        }
        return field.Value.ValueKind == JsonValueKind.String && LogText.Moment(field.Value.GetString()) is { } at && LogText.SameMoment(at, At);
    }

    /// <summary>A field's value beside a message: one short line; of a failure, what it says of itself.</summary>
    private static string Brief(JsonElement value)
    {
        var text = Plain(value);
        if (Said("message") is { } message) text = Said("type") is { Length: > 0 } type ? $"{type}: {message}" : Said("name") is { Length: > 0 } name ? $"{name}: {message}" : message;
        text = string.Join(' ', text[..Math.Min(400, text.Length)].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > 160 ? Cut(text, 159) + "…" : text;

        string? Said(string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var part) && part.ValueKind == JsonValueKind.String ? part.GetString() : null;
    }

    /// <summary>The beginning of a text. A sign that takes two letters is not cut in half.</summary>
    internal static string Cut(string text, int most) => text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];

    /// <summary>The fields, the ones inside others by their whole name ("err.message"), the ones nobody reads last.</summary>
    public IReadOnlyList<LogFact> Facts
    {
        get
        {
            var all = new List<LogFact>();
            foreach (var (name, value) in Attributes.OrderBy(one => Routine(one.Name) || ToldByTime(one))) Add(name, value, false);
            return all;

            void Add(string name, JsonElement value, bool inside)
            {
                if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Any())
                {
                    foreach (var one in value.EnumerateObject()) Add($"{name}.{one.Name}", one.Value, true);
                    return;
                }
                var text = Plain(value);
                all.Add(new(name, text, !inside && text != "" && value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False));
            }
        }
    }

    // MARK: As JSON

    private static readonly JsonWriterOptions Close = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }, Open = Close with { Indented = true, NewLine = "\n" };

    /// <summary>A text as it is, anything else as JSON.</summary>
    internal static string Plain(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : Written(value.WriteTo);

    /// <summary>The fields alone, or nothing where there are none.</summary>
    public string Fields => Attributes.Count == 0 ? "" : Written(Write);

    /// <summary>Everything that is known about it, as JSON.</summary>
    /// <param name="message">All of what it says, when it goes on over other lines.</param>
    /// <param name="reads">For eyes: over as many rows as it takes.</param>
    public string Json(string? message = null, Guid? project = null, Guid? environment = null, bool reads = false) => Written(to =>
    {
        to.WriteStartObject();
        to.WriteString("timestamp", Ts);
        to.WriteString("message", message ?? Message);
        to.WriteString("severity", Level);
        to.WritePropertyName("attributes");
        Write(to);
        to.WriteStartObject("tags");
        foreach (var (name, id) in new[] { ("project", project), ("environment", environment), ("service", Service) }) if (id is { } known) to.WriteString(name, known);
        foreach (var (name, tag) in new[] { ("serviceName", ServiceName), ("deployment", Deployment), ("replica", Replica), ("stream", Stream) }) to.WriteString(name, tag);
        to.WriteEndObject();
        to.WriteEndObject();
    }, reads);

    private void Write(Utf8JsonWriter to)
    {
        to.WriteStartObject();
        foreach (var (name, value) in Attributes)
        {
            to.WritePropertyName(name);
            value.WriteTo(to);
        }
        to.WriteEndObject();
    }

    private static string Written(Action<Utf8JsonWriter> write, bool reads = false)
    {
        using var bytes = new MemoryStream();
        using (var to = new Utf8JsonWriter(bytes, reads ? Open : Close)) write(to);
        return Encoding.UTF8.GetString(bytes.GetBuffer(), 0, (int)bytes.Length);
    }
}

/// <summary>Some lines, the oldest first, and whether there are more.</summary>
/// <param name="Oldest">The cursor of its first line.</param>
public sealed record LogPage(IReadOnlyList<LogRecord> Lines, bool More = false, string? Oldest = null)
{
    /// <summary>The same lines as they are read.</summary>
    public IReadOnlyList<LogLine> Read => field ??= [.. Lines.Select(line => line.Line)];

    public static LogPage Of(JsonElement answer)
    {
        var lines = answer.TryGetProperty("entries", out var all) && all.ValueKind == JsonValueKind.Array ? all.EnumerateArray().Select(LogRecord.Of).OfType<LogRecord>().ToArray() : [];
        var oldest = answer.TryGetProperty("oldest", out var first) && first.ValueKind == JsonValueKind.String ? first.GetString() : null;
        return new(lines, answer.TryGetProperty("hasMore", out var more) && more.ValueKind == JsonValueKind.True, oldest ?? lines.FirstOrDefault()?.Cursor());
    }
}
