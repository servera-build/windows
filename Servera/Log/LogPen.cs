using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.UI.Text;
using Servera.Core;
using Servera.Core.Log;
using Servera.Look;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Servera.Log;

/// <summary>Writes the lines of a log, and knows how wide their letters are.</summary>
internal sealed class LogPen
{
    /// <summary>The terminal's own letters come with it, and not every Windows has them.</summary>
    private static readonly string Face = CanvasFontSet.GetSystemFontSet().GetMatchingFonts([new(CanvasFontPropertyIdentifier.FamilyName, "Cascadia Mono", "")]).Fonts.Count > 0 ? "Cascadia Mono" : "Consolas";
    private readonly CanvasTextFormat _row = Written(CanvasWordWrapping.NoWrap), _rows = Written(CanvasWordWrapping.Wrap), _letters = Written(CanvasWordWrapping.Character);
    /// <summary>The name of a day is the app's word, not a program's. It stands on its foot.</summary>
    private readonly CanvasTextFormat _day = new() { FontFamily = Text.InterFile, FontWeight = FontWeights.Medium, WordWrapping = CanvasWordWrapping.NoWrap, VerticalAlignment = CanvasVerticalAlignment.Bottom };

    public LogPen()
    {
        // As large as the person set letters in Windows.
        var grown = new UISettings().TextScaleFactor;
        (Row, _row.FontSize) = (Math.Round(20 * grown), (float)(DesignTokens.Type("caption") * grown));
        using var sample = LayOut(new('0', 100), _row, float.MaxValue);
        Letter = sample.LayoutBoundsIncludingTrailingWhitespace.Width / 100;
        var line = sample.LineMetrics[0];
        _day.FontSize = _row.FontSize;
        foreach (var format in new[] { _row, _rows, _letters }) (format.FontSize, format.LineSpacing, format.LineSpacingBaseline) = (_row.FontSize, (float)Row, (float)(Row - line.Height) / 2 + line.Baseline);
    }

    public double Letter { get; }
    public double Row { get; }

    private static CanvasTextFormat Written(CanvasWordWrapping wraps) => new() { FontFamily = Face, WordWrapping = wraps };

    private static CanvasTextLayout LayOut(string text, CanvasTextFormat format, float width) => new(CanvasDevice.GetSharedDevice(), text, format, width, float.MaxValue);

    // MARK: Letters of other widths

    /// <summary>The rows of a text whose letters are not all one wide.</summary>
    /// <param name="words">Off, a row ends where its room does.</param>
    public IReadOnlyList<Range> Rows(string text, double width, bool words)
    {
        using var all = LayOut(text, words ? _rows : _letters, (float)width);
        var (rows, at) = (new List<Range>(), 0);
        foreach (var line in all.LineMetrics)
        {
            rows.Add(at..(at + line.CharacterCount - line.TrailingWhitespaceCount));
            at += line.CharacterCount;
        }
        return rows;
    }

    /// <summary>The letter of a row that is closest to a place in it.</summary>
    public int Closest(LogItem item, Range row, double x)
    {
        using var written = LayOut(item.Text[row], _row, float.MaxValue);
        written.HitTest((float)x, (float)Row / 2, out var letter, out var after);
        return letter.CharacterIndex + (after ? letter.CharacterCount : 0);
    }

    // MARK: Writing

    /// <param name="seen">From which height to which it is in sight.</param>
    /// <param name="words">What was searched for.</param>
    /// <param name="lit">Its message is open, or the pointer is on it.</param>
    /// <param name="marked">What is marked of it, to be copied.</param>
    public void Write(CanvasDrawingSession to, LogLayout layout, LogItem item, (double Top, double Bottom) seen, IReadOnlyList<string> words, bool lit, Range? marked)
    {
        var (line, look) = (item.Line, layout.Look);
        var (inset, top) = ((float)look.Inset, (float)LogLayout.LineY(item));
        if (item.Day is { } day) to.DrawText(Format.Day(day, DateTimeOffset.Now), inset, top - 9, Inks.Colour("fg-muted"), _day);
        if (lit) to.FillRectangle(0, top, (float)look.Width, (float)item.Bottom - top, Inks.Colour("surface-2"));
        if (item.Is(LogMark.Fails)) to.FillRectangle(inset / 2 - (inset > 24 ? 0 : 2), top, 3, (float)item.Bottom - top, Inks.Colour("danger"));
        if (layout.HeadY(item) is { } head) Head(to, layout, item, (float)head, lit);
        var ink = Inks.Colour(line.Under ? "fg-muted" : "fg");
        var (first, count) = layout.InSight(item, seen.Top, seen.Bottom).GetOffsetAndLength(item.Rows.Count);
        if (count == 0) return;
        var part = item.Rows[first].Start..item.Rows[first + count - 1].End;
        var hits = LogLayout.Hits(item.Text, words, part);
        var y = (float)(layout.RowsY(item) + first * Row);
        for (var i = first; i < first + count; i++)
        {
            var row = item.Rows[i];
            var cut = item.Shape.Cut && i == item.Rows.Count - 1;
            // Most rows are letters of one width and one colour.
            using var other = item.Shape is { Even: true, Named.Count: 0 } && !cut ? null : Coloured(item, row, cut);
            foreach (var hit in hits) Fill(row, hit, Inks.Colour("fg"), 0.15);
            if (marked is { } some)
            {
                // An empty row is marked too.
                if (row.Start.Value == row.End.Value) { if (some.Start.Value <= row.Start.Value && row.End.Value <= some.End.Value) to.FillRectangle((float)layout.TextX, y, (float)Letter, (float)Row, Faint(Marks, 0.4)); }
                else Fill(row, some, Marks, 0.4);
            }
            if (other != null) to.DrawTextLayout(other, (float)layout.TextX, y, ink);
            else to.DrawText(item.Text[row], (float)layout.TextX, y, ink, _row);
            y += (float)Row;

            void Fill(Range row, Range part, Color color, double strength)
            {
                int start = row.Start.Value, from = Math.Max(part.Start.Value, start), end = Math.Min(part.End.Value, row.End.Value);
                if (from >= end) return;
                var (a, b) = (X(from - start), X(end - start));
                to.FillRectangle((float)(layout.TextX + a), y, (float)(b - a), (float)Row, Faint(color, strength));
            }

            double X(int at) => item.Shape.Even ? at * Letter : at == 0 ? 0 : other!.GetCaretPosition(at - 1, true).X;
        }
    }

    /// <summary>When it was written, and by whom. Several lines of one second say it once; the one that is pointed at says it again.</summary>
    private void Head(CanvasDrawingSession to, LogLayout layout, LogItem item, float y, bool lit)
    {
        var look = layout.Look;
        if (lit || layout.Stacks || !item.Is(LogMark.SameTime)) to.DrawText(Format.Time(item.Line.At), (float)look.Inset, y, Inks.Colour("fg-subtle"), _row);
        // With large letters they stand under the time.
        var under = layout.Stacks && layout.HeadRows > 1;
        for (var i = 0; i < look.Columns.Count; i++)
        {
            var column = look.Columns[i];
            if (item.Line.Cell(column.Id) is not { } word) continue;
            var x = layout.ColumnX[i] + (column.End && !layout.Stacks ? Math.Max(0, column.Letters - word.Length) * Letter : 0) - (under ? layout.ColumnX[0] - look.Inset : 0);
            var most = layout.Stacks ? (int)((look.Width - look.Inset - x) / Letter) : column.Letters;
            if (most < 2) continue;
            to.DrawText(word.Length > most ? word[..(most - 1)] + "…" : word, (float)x, under ? y + (float)Row : y, Inks.Colour("fg-muted"), _row);
        }
    }

    /// <summary>A row with the names of its fields, their values, or the mark that more was written.</summary>
    private CanvasTextLayout Coloured(LogItem item, Range row, bool cut)
    {
        int start = row.Start.Value, length = row.End.Value - start;
        var written = LayOut(item.Text[row] + (cut ? "…" : ""), _row, float.MaxValue);
        foreach (var (part, value) in item.Shape.Named)
        {
            int from = Math.Max(part.Start.Value - start, 0), end = Math.Min(part.End.Value - start, length);
            if (from < end) written.SetColor(from, end - from, Inks.Colour(value ? "fg-muted" : "fg-subtle"));
        }
        if (cut) written.SetColor(length, 1, Inks.Colour("fg-subtle"));
        return written;
    }

    /// <summary>What Windows marks things with.</summary>
    private static Color Marks => new UISettings().GetColorValue(UIColorType.Accent);

    private static Color Faint(Color color, double strength) => Color.FromArgb((byte)(255 * strength), color.R, color.G, color.B);
}
