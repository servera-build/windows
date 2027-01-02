using System.Text.RegularExpressions;
using Servera.Core.Model;

namespace Servera.Core.Log;

/// <summary>A field of a structured line, beside its message.</summary>
public sealed record LogField(string Name, string Value);

/// <summary>A line of a log as it is shown.</summary>
/// <param name="Id">Every line has a higher one than the line before it.</param>
/// <param name="Fails">It is an error.</param>
/// <param name="Under">Printed under a line that says more: in a build, what each command wrote.</param>
public sealed partial record LogLine(long Id, DateTimeOffset At, string Text, bool Fails = false, bool Under = false)
{
    public IReadOnlyList<LogField> Fields { get; init; } = [];
    /// <summary>What stands between the time and the message, by the column it belongs to.</summary>
    public IReadOnlyList<(string Column, string Word)> Cells { get; init; } = [];
    /// <summary>Where it was written. Lines of one place can belong together; one without a place stands alone.</summary>
    public string? Place { get; init; }

    public string? Cell(string column)
    {
        foreach (var (name, word) in Cells) if (name == column) return word;
        return null;
    }

    /// <summary>
    /// A line of a deployment, without the marks the server sets for a terminal: the log has its own. Servera's own lines stand
    /// out from what the build and the app print under them.
    /// </summary>
    public static LogLine Of(DeploymentLine line)
    {
        var says = LogText.Plain(line.Line).Replace("\t", "    ");
        var fails = line.Level == "error" || says.StartsWith('✖');
        var under = !fails && says.Length > 0 && char.IsWhiteSpace(says[0]);
        if (says.Length > 1 && says[0] is '▸' or '✖' or '✔' && says[1] == ' ') says = says[2..];
        else if (says.StartsWith("  │ ", StringComparison.Ordinal)) says = "  " + says[4..];
        return new(line.Seq, line.Ts, says, fails, under);
    }

    /// <summary>Those with a word in them, whatever its capitals.</summary>
    public static IReadOnlyList<LogLine> With(string word, IReadOnlyList<LogLine> lines) => word == "" ? lines : [.. lines.Where(line => line.Text.Contains(word, StringComparison.OrdinalIgnoreCase))];

    /// <summary>As it is read aloud.</summary>
    public string Spoken => string.Join(", ", ((string[])[Fails ? "Error" : "", Format.Time(At), .. Cells.Select(cell => cell.Word), Text.Trim(), string.Join(", ", Fields.Select(one => $"{one.Name} {one.Value}"))]).Where(part => part != ""));

    // MARK: Which lines make one message

    /// <summary>
    /// Whether it goes on from the line its place wrote before it: a program wrote both in one breath, a stack trace or
    /// something printed, and they are read as one message.
    /// </summary>
    public bool GoesOnFrom(LogLine last) => Place != null && Place == last.Place && (At - last.At).Duration() < TimeSpan.FromSeconds(1) && (Continues || ContinuesFrom(last.Text));

    /// <summary>
    /// Whether it begins as a line does that goes on from any before it: blank, set in, closing what was opened, or a step of a
    /// stack trace. Thousands of lines are asked, so most are told by a letter.
    /// </summary>
    private bool Continues => Text == "" ? Fields.Count == 0 : Text[0] switch
    {
        ' ' => Text.StartsWith("  ", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(Text),
        '}' or ']' or ')' => Closes().IsMatch(Text),
        'a' => Text.StartsWith("at ", StringComparison.Ordinal),
        'c' => Text.StartsWith("created by ", StringComparison.Ordinal),
        'g' or 'C' or 'S' or 'D' or 'T' or '.' or '#' => Traces().IsMatch(Text),
        _ => false,
    };

    /// <summary>
    /// The same for one that goes on only from a certain other: a call in Go after the place of the one before it, what Python
    /// raised after where.
    /// </summary>
    private bool ContinuesFrom(string last) =>
        Text.EndsWith(')') && (last.StartsWith("goroutine ", StringComparison.Ordinal) || last.StartsWith("    ", StringComparison.Ordinal) && GoPlace().IsMatch(last)) && GoCall().IsMatch(Text)
        || last.StartsWith("  ", StringComparison.Ordinal) && PythonPlace().IsMatch(last) && Raised().IsMatch(Text);

    [GeneratedRegex(@"^[}\])]+[;,]?\z")]
    private static partial Regex Closes();

    [GeneratedRegex(@"^(?:goroutine \d+ \[|Caused by\b|Stack trace:\z|During handling of the above |The above exception |\.{3} \d+ more|#\d+ (?:\S+\(\d+\)|\{main\}))")]
    private static partial Regex Traces();

    [GeneratedRegex(@"\.(?:go|s):\d")]
    private static partial Regex GoPlace();

    [GeneratedRegex(@"^[\w./-]+\.\S+\(.*\)\z")]
    private static partial Regex GoCall();

    [GeneratedRegex("^ {2,}(?! |at )")]
    private static partial Regex PythonPlace();

    [GeneratedRegex(@"^(?:[a-z_]\w*(?:\.\w+)+|\w*(?:Error|Exception|Exit|Interrupt|Timeout|Warning))(?:: |:?\z)")]
    private static partial Regex Raised();
}
