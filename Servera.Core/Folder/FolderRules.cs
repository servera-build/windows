using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Servera.Core.Folder;

/// <summary>Why something of a folder stays on this PC (the server's words, internal/plan/leave.go).</summary>
public enum FolderWhy { Secret, Installed, Built, History, Ignored, Link, Name, Junk }

/// <summary>
/// What of a folder never travels. The list is the server's (<c>shared/leave.json</c>), which applies it once
/// more; <c>shared/vectors.json</c> holds both to the same answers.
/// </summary>
public static class FolderRules
{
    private static readonly LeaveFile File = Read();
    private static readonly Dictionary<string, (FolderWhy Why, Globs Has)> Besides =
        File.Beside.ToDictionary(b => b.Key, b => (b.Value.Why, new Globs(b.Value.Files)));
    private static readonly Globs Junk = new(File.Junk), Open = new(File.Open), Secret = new(File.Secret), MayHold = new(File.Private.Files);
    private static readonly Regex KeyStart = new(File.Private.Start, RegexOptions.CultureInvariant);
    private static readonly Regex[] KeyMarks = [.. File.Private.Marks.Select(m => new Regex(m, RegexOptions.CultureInvariant))];

    private static LeaveFile Read()
    {
        using var json = typeof(FolderRules).Assembly.GetManifestResourceStream("leave.json")!;
        return JsonSerializer.Deserialize(json, LeaveJson.Default.LeaveFile)!;
    }

    /// <summary>Why a folder never travels, by its name.</summary>
    public static FolderWhy? OfFolder(string path)
    {
        var parts = path.Split('/');
        if (File.Folders.TryGetValue(parts[^1], out var why)) return why;
        return parts.Length > 1 && File.Folders.TryGetValue($"{parts[^2]}/{parts[^1]}", out why) ? why : null;
    }

    /// <summary>Why a folder stays next to these files: <c>target</c> beside a Cargo.toml.</summary>
    public static FolderWhy? OfFolder(string path, IEnumerable<string> beside) =>
        Besides.TryGetValue(Base(path), out var rule) && beside.Any(rule.Has.Fit) ? rule.Why : null;

    /// <summary>Why a folder stays that has this file in it.</summary>
    public static FolderWhy? Holds(string name) => File.Holds.TryGetValue(name, out var why) ? why : null;

    /// <summary>Why a file stays, by its name. ".env " and ".env." are .env on some computers.</summary>
    public static FolderWhy? OfFile(string path)
    {
        var name = path.TrimEnd('.', ' ');
        return Junk.Fit(name) ? FolderWhy.Junk : !Open.Fit(name) && Secret.Fit(name) ? FolderWhy.Secret : null;
    }

    /// <summary>A .env file with values in it.</summary>
    public static bool IsEnv(string path)
    {
        var name = Base(path).TrimEnd('.', ' ').ToLowerInvariant();
        return (name == ".env" || name.StartsWith(".env.", StringComparison.Ordinal)) && !Open.Fit(name);
    }

    /// <summary>Whether a file is a private key, by how it begins, whatever it is called.</summary>
    public static bool StartsAsKey(string text) => KeyStart.IsMatch(text);

    /// <summary>Whether a file of this name may hold a key in the middle of other things.</summary>
    public static bool MayHoldKey(string path) => MayHold.Fit(path.TrimEnd('.', ' '));

    /// <summary>Whether what is in such a file is a private key or an access token.</summary>
    public static bool HoldsKey(string text) => KeyMarks.Any(m => m.IsMatch(text));

    internal static string Base(string path) => path[(path.LastIndexOf('/') + 1)..];
}

internal sealed record LeaveBeside(FolderWhy Why, string[] Files);
internal sealed record LeavePrivate(string Start, string[] Files, string[] Marks);
internal sealed record LeaveFile(
    Dictionary<string, FolderWhy> Folders, Dictionary<string, LeaveBeside> Beside, Dictionary<string, FolderWhy> Holds,
    string[] Junk, string[] Secret, string[] Open, LeavePrivate Private);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(LeaveFile))]
internal sealed partial class LeaveJson : JsonSerializerContext;

/// <summary>
/// File names with "*" and "?" in them, whatever their case; one with a slash names its folder too. A folder may
/// have a hundred thousand files, so plain names are looked up.
/// </summary>
internal sealed class Globs
{
    private readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Regex Fits, int Parts)> patterns = [];

    public Globs(IEnumerable<string> list)
    {
        foreach (var one in list)
        {
            if (one.AsSpan().IndexOfAny("*?/") < 0) { names.Add(one); continue; }
            var pattern = Regex.Escape(one).Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
            patterns.Add((new($@"^{pattern}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking), one.Count(c => c == '/') + 1));
        }
    }

    public bool Fit(string path) => names.Contains(FolderRules.Base(path)) || patterns.Any(p => p.Fits.IsMatch(Last(path, p.Parts)));

    /// <summary>The last parts of a path.</summary>
    private static string Last(string path, int parts)
    {
        var at = path.Length;
        while (parts-- > 0 && at > 0) at = path.LastIndexOf('/', at - 1);
        return at <= 0 ? path : path[(at + 1)..];
    }
}
