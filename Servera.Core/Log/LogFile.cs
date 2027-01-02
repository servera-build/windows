using System.Globalization;

namespace Servera.Core.Log;

/// <summary>How lines are written down.</summary>
public enum LogFormat { Text, Json, Csv }

/// <summary>The lines of a search as a file, or on the clipboard: all of its span, not only what the list has read.</summary>
public static class LogFile
{
    /// <summary>The most lines one file holds.</summary>
    public const int Most = 50_000;

    /// <summary>Every line of a search, the oldest first: page by page from the newest.</summary>
    /// <param name="read">Told how many there are by now.</param>
    public static async Task<IReadOnlyList<LogRecord>> All(ILogSource source, string q, LogSpan span, Action<int> read, CancellationToken stop, int most = Most)
    {
        var pages = new List<IReadOnlyList<LogRecord>>();
        string? before = null;
        for (var n = 0; n < most;)
        {
            var page = await source.Page(q, span, before: before, limit: 1000, stop: stop);
            if (page.Lines.Count == 0) break;
            pages.Add(page.Lines);
            n += page.Lines.Count;
            read(Math.Min(n, most));
            if (!page.More || page.Oldest == null) break;
            before = page.Oldest;
        }
        pages.Reverse();
        var all = pages.SelectMany(page => page).ToArray();
        return all.Length > most ? all[^most..] : all;
    }

    public static string Written(IReadOnlyList<LogRecord> lines, LogFormat format) => string.Join('\n', format switch
    {
        LogFormat.Json => lines.Select(line => line.Json()),
        LogFormat.Csv => lines.Select(line => string.Join(',', ((string[])[line.Ts, line.ServiceName, line.Level, line.Message, line.Fields, line.Deployment, line.Replica]).Select(Cell)))
            .Prepend("timestamp,service,level,message,attributes,deployment,replica"),
        _ => lines.Select(line => $"{line.Ts} {line.ServiceName} [{line.Level}] {LogText.Plain(line.Message)}{(line.Fields == "" ? "" : $" {line.Fields}")}"),
    });

    private static string Cell(string text) => text.AsSpan().ContainsAny("\",\r\n") ? $"\"{text.Replace("\"", "\"\"")}\"" : text;

    public static string Ending(LogFormat format) => format switch { LogFormat.Json => ".jsonl", LogFormat.Csv => ".csv", _ => ".log" };

    /// <summary>"api-2026-12-22-14-02", without its ending.</summary>
    public static string Name(string name, DateTimeOffset now) => $"{name}-{now.LocalDateTime.ToString("yyyy-MM-dd-HH-mm", CultureInfo.InvariantCulture)}";
}
