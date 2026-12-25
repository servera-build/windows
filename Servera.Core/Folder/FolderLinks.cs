namespace Servera.Core.Folder;

/// <summary>
/// Where the links and junctions of a folder lead. Windows keeps a junction's target as a whole path of this PC, and
/// a link's as it was typed; in the archive both are relative to the link, with forward slashes.
/// </summary>
internal sealed class FolderLinks
{
    /// <summary>What was given: where it is on this PC, and what it is called in the archive.</summary>
    private readonly List<(string From, string Path)> given = [];

    public void Add(string from, string path) => given.Add((Path.TrimEndingDirectorySeparator(LongPath.Without(from)), path));

    /// <summary>What a link holds in the archive; null when it leads out of what was given.</summary>
    /// <param name="path">The link's own path in the archive.</param>
    /// <param name="from">The link on this PC.</param>
    /// <param name="target">Where it leads, as Windows has it.</param>
    public string? Inside(string path, string from, string target)
    {
        target = LongPath.Without(target);
        // Another disk that is mounted here: .NET hands over \\?\Volume{...} without its beginning, like a name in this folder.
        if (target.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase)) return null;
        target = Path.IsPathFullyQualified(target) ? LongPath.With(target) : target.Replace('/', '\\');
        var whole = Path.TrimEndingDirectorySeparator(LongPath.Without(Path.GetFullPath(target, LongPath.With(Path.GetDirectoryName(from)!))));
        foreach (var (root, name) in given)
        {
            if (!whole.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = whole[root.Length..];
            // "C:\shop-old" is not in "C:\shop"; the root of a drive ends with its slash.
            if (rest.Length > 0 && rest[0] != '\\' && !root.EndsWith('\\')) continue;
            if (!FolderReader.Named(rest, out var below)) return null;
            string[] to = [.. $"{name}/{below.Replace('\\', '/')}".Split('/', StringSplitOptions.RemoveEmptyEntries)];
            var at = path.Split('/')[..^1];
            var same = 0;
            while (same < to.Length && same < at.Length && to[same] == at[same]) same++;
            var link = string.Join('/', [.. Enumerable.Repeat("..", at.Length - same), .. to[same..]]);
            return link.Length == 0 ? "." : link;
        }
        return null;
    }
}

/// <summary>
/// Paths with <c>\\?\</c> before them, which Windows takes as they are. Without it, a file that WSL or git made as
/// ".env " or "notes." opens the one without the space or the dot.
/// </summary>
internal static class LongPath
{
    private const string Mark = @"\\?\", Share = @"\\?\UNC\";

    public static string With(string path)
    {
        if (path.StartsWith(Mark, StringComparison.Ordinal)) return path;
        path = path.Replace('/', '\\');
        // GetFullPath takes a dot or a space off the end of a name: only for a path that needs it.
        if (!Path.IsPathFullyQualified(path) || path.Split('\\').Any(p => p is "." or "..")) path = Path.GetFullPath(path);
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? Share + path[2..] : Mark + path;
    }

    public static string Without(string path) =>
        path.StartsWith(Share, StringComparison.OrdinalIgnoreCase) ? @"\\" + path[Share.Length..]
        : path.StartsWith(Mark, StringComparison.Ordinal) ? path[Mark.Length..] : path;
}
