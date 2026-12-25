namespace Servera.Core.Folder;

/// <summary>
/// A folder of this PC as one file for <c>POST /plans</c> (ADR 0106): without what is installed or built again on
/// the server and without secrets, as the dashboard and <c>servera up</c> pack one. Or an archive, which is sent as
/// it is.
/// </summary>
public sealed class PackedFolder : IDisposable
{
    /// <summary>What stayed here, a folder with a slash at the end.</summary>
    public readonly record struct Kept(string Path, FolderWhy Why);

    /// <summary>How far it is: files that were read, then bytes that were packed.</summary>
    public abstract record Step
    {
        public sealed record Read(int Files) : Step;
        public sealed record Pack(long Done, long Total) : Step;
    }

    /// <summary>The most the server takes, unpacked (internal/archive).</summary>
    public sealed record Limits(int Files = 100_000, long Bytes = 2L << 30, int Depth = 32);

    /// <summary>And the most it takes packed.</summary>
    public const long Most = 1L << 30;

    private static readonly string[] Endings = [".zip", ".tar.gz", ".tgz"];
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".heic", ".heif", ".webp", ".raw", ".cr2", ".nef", ".arw", ".dng", ".tif", ".tiff", ".psd",
        ".mov", ".mp4", ".m4v", ".avi", ".mkv", ".mp3", ".m4a", ".wav", ".flac", ".aac",
    };

    private readonly bool made;

    private PackedFolder(string name, string file, bool made)
    {
        (Name, File, this.made) = (name, file, made);
        Bytes = new FileInfo(file).Length;
    }

    public string Name { get; }
    /// <summary>The path of the archive.</summary>
    public string File { get; }
    public long Bytes { get; }
    /// <summary>How many files were packed; none for an archive.</summary>
    public int Files { get; private init; }
    public IReadOnlyList<Kept> Left { get; private init; } = [];
    /// <summary>The values of its .env files by folder, "" for the folder itself: they stay here until Deploy.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, string>> Env { get; private init; } = new Dictionary<string, Dictionary<string, string>>();
    public string Type => File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "application/zip" : "application/gzip";

    /// <summary>Removes what was packed here. An archive of the person's own stays.</summary>
    public void Dispose() { if (made) System.IO.File.Delete(File); }

    /// <summary>How an archive's name ends; null for what is none.</summary>
    public static string? Ending(string name) => Endings.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>A .zip or a .tar.gz, sent as it is.</summary>
    public static PackedFolder Archive(string path)
    {
        var name = Path.GetFileName(path);
        var ending = Ending(name) ?? throw new ArgumentException("not an archive", nameof(path));
        PackedFolder archive;
        try { archive = new(name[..^ending.Length], path, made: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new FolderProblem($"{name} could not be read."); }
        return archive.Bytes <= Most ? archive : throw new FolderProblem(
            $"{name} is {Format.Bytes(archive.Bytes)}, and {Format.Bytes(Most)} is the most that can be sent. Drop the folder itself: what is installed or built again stays here.");
    }

    /// <summary>
    /// Reads a folder, or what was dropped without one, and packs what an app is made of into a file in
    /// <paramref name="room"/>. It takes a while: not for the window's own thread.
    /// </summary>
    public static PackedFolder Pack(IReadOnlyList<string> given, string name, string room, Limits? most = null, Action<Step>? tell = null, CancellationToken stop = default)
    {
        var reader = new FolderReader(most ?? new(), tell ?? (_ => { }), stop);
        reader.Read(given);
        // Nothing in an album can run, and a gigabyte of it need not travel to be told so.
        if (reader.Bytes > 20 << 20 && reader.Files.All(f => Pictures.Contains(Path.GetExtension(f.Path))))
            throw new FolderProblem("There are only pictures in this folder, and nothing that shows them. Add an index.html.");
        var file = Path.Combine(room, $"folder-{Guid.NewGuid()}.tar.gz");
        try
        {
            Directory.CreateDirectory(room);
            reader.Write(file);
            var packed = new PackedFolder(name, file, made: true) { Files = reader.Files.Count, Left = reader.Left, Env = reader.Env };
            return packed.Bytes <= Most ? packed : throw new FolderProblem(
                $"Packed, it is {Format.Bytes(packed.Bytes)}, and {Format.Bytes(Most)} is the most that can be sent. Name what the app does not need in a .gitignore.");
        }
        catch (Exception e)
        {
            if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
            // ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL
            if (e is IOException && (e.HResult & 0xFFFF) is 39 or 112) throw new FolderProblem("There is no room to pack it.");
            if (e is IOException or UnauthorizedAccessException) throw new FolderProblem("It could not be packed.");
            throw;
        }
    }
}
