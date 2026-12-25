using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Servera.Core.Folder;

/// <summary>Goes through a folder and keeps what an app is made of.</summary>
internal sealed class FolderReader(PackedFolder.Limits most, Action<PackedFolder.Step> tell, CancellationToken stop)
{
    /// <param name="Content">Sent in place of what the file holds.</param>
    /// <param name="Link">Where a link leads; it has nothing in it.</param>
    public sealed record Found(string Path, string From, long Size, DateTimeOffset Modified, bool Runs = false, byte[]? Content = null, string? Link = null);

    /// <summary>Something in a folder, by the name it has in the archive. A link is never a folder.</summary>
    private sealed record Inside(string Name, FileSystemInfo Info, string? Target)
    {
        public bool IsFolder => Target is null && Info is DirectoryInfo;
    }

    /// <summary>Up to here a file is read whole, to look for a key in it. The other apps have the same limit.</summary>
    private const int Small = 1 << 20;
    /// <summary>How much of a file says whether it is a key, in UTF-16 as well.</summary>
    private const int Start = 512;
    /// <summary>What a later one of these says goes before; .env.test and .env.development are not for a server.</summary>
    private static readonly string[] Order = [".env", ".env.production", ".env.local", ".env.production.local"];
    /// <summary>Hidden files count, and a folder that may not be read is said.</summary>
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    private readonly FolderIgnore ignore = new();
    private readonly FolderLinks links = new();
    /// <summary>What the folders right inside it weigh.</summary>
    private readonly Dictionary<string, (int Files, long Bytes)> parts = [];
    /// <summary>Which .env a value came from.</summary>
    private readonly Dictionary<(string At, string Name), int> ranks = [];

    public List<Found> Files { get; } = [];
    public List<PackedFolder.Kept> Left { get; } = [];
    public Dictionary<string, Dictionary<string, string>> Env { get; } = [];
    public long Bytes { get; private set; }

    // Reading

    public void Read(IReadOnlyList<string> given)
    {
        // What was dropped is followed when it is a link itself: the person chose what is behind it.
        var inside = given.Select(path =>
        {
            var from = LongPath.With(Path.TrimEndingDirectorySeparator(path));
            var name = Path.GetFileName(from);
            // A drive has no name of its own.
            var called = name.Length > 0 ? name : path;
            FileSystemInfo info = Directory.Exists(from) ? new DirectoryInfo(from) : new FileInfo(from);
            try
            {
                // Windows cannot say where a drive leads, and it leads nowhere.
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && info.ResolveLinkTarget(returnFinalTarget: true) is { } real) info = Entry(LongPath.With(real.FullName), info is DirectoryInfo);
            }
            catch (Exception e) when (Unreadable(e)) { throw Unread(called); }
            if (!info.Exists) throw Unread(called);
            return (Name: name, Called: called, From: from, Info: info);
        }).ToList();
        var folder = inside is [{ Info: DirectoryInfo }];
        foreach (var (name, _, from, info) in inside)
        {
            links.Add(from, folder ? "" : name);
            links.Add(info.FullName, folder ? "" : name);
        }
        if (folder) Walk((DirectoryInfo)inside[0].Info, inside[0].Called, "", 0);
        else Walk(inside.Select(i => new Inside(i.Name, i.Info, null)), "", 0);
    }

    private static FileSystemInfo Entry(string path, bool folder) => folder ? new DirectoryInfo(path) : new FileInfo(path);

    private void Walk(DirectoryInfo folder, string called, string at, int depth)
    {
        stop.ThrowIfCancellationRequested();
        if (depth > most.Depth) throw new FolderProblem($"There are folders within folders more than {most.Depth} deep in {at.Split('/')[0]}.");
        List<Inside> inside;
        try { inside = [.. folder.EnumerateFileSystemInfos("*", Everything).Select(i => new Inside(i.Name, i, i.LinkTarget))]; }
        catch (Exception e) when (Unreadable(e)) { throw Unread(called); }
        Walk(inside, at, depth);
    }

    private void Walk(IEnumerable<Inside> nodes, string at, int depth)
    {
        string In(string name) => at.Length == 0 ? name : $"{at}/{name}";
        var inside = new List<Inside>();
        var names = new HashSet<string>();
        foreach (var node in nodes)
        {
            // Two names that are one in NFC would be one file too many for the server.
            if (Named(node.Name, out var name) && names.Add(name)) inside.Add(node with { Name = name });
            else Left.Add(new(In(name) + (node.IsFolder ? "/" : ""), FolderWhy.Name));
        }
        inside.Sort((a, b) => Encoding.UTF8.GetBytes(a.Name).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b.Name)));
        var files = inside.Where(i => !i.IsFolder).Select(i => i.Name).ToList();
        if (at.Length > 0 && files.Select(FolderRules.Holds).FirstOrDefault(w => w is not null) is { } held) { Left.Add(new(at + "/", held)); return; }
        foreach (var name in (string[])[".gitignore", ".serveraignore"])
        {
            // One that is a link is not read by git either.
            if (inside.Find(i => i.Name == name && i.Target is null && !i.IsFolder) is { } own) ignore.Add(at, Text(own.Info.FullName, In(name), Small));
        }
        foreach (var one in inside)
        {
            var path = In(one.Name);
            if (!one.IsFolder) { Take(path, one, at); continue; }
            var why = FolderRules.OfFolder(path) ?? FolderRules.OfFolder(path, files) ?? (ignore.Has(path, dir: true) ? FolderWhy.Ignored : null);
            if (why is null) Walk((DirectoryInfo)one.Info, path, path, depth + 1);
            else if (why != FolderWhy.Junk) Left.Add(new(path + "/", why.Value));
        }
    }

    private void Take(string path, Inside one, string at)
    {
        var why = FolderRules.OfFile(path);
        if (why == FolderWhy.Junk) return;
        var from = one.Info.FullName;
        if (one.Target is not null || !Opens(one.Info))
        {
            // Only its name and where it leads are looked at, never what is behind it.
            var link = one.Target is null ? null : links.Inside(path, from, one.Target);
            why ??= link is null ? FolderWhy.Link : ignore.Has(path, dir: false) ? FolderWhy.Ignored : null;
            if (why is not null) Left.Add(new(path, why.Value));
            else Add(new(path, from, 0, Time(one.Info), Link: link));
            return;
        }
        // Windows writes a file's size into its folder late: ask the file.
        one.Info.Refresh();
        if (!one.Info.Exists) return;
        var size = ((FileInfo)one.Info).Length;
        var small = size <= Small;
        var name = FolderRules.Base(path);
        if (small && FolderRules.IsEnv(path))
        {
            // Its names go with the folder, so that the plan knows them; its values stay.
            var content = Text(from, path, Small);
            foreach (var (key, value) in FolderEnv.Read(content)) Keep(at, name, key, value);
            Files.Add(new(path, from, size, Time(one.Info), Content: Encoding.UTF8.GetBytes(FolderEnv.NamesOnly(content))));
        }
        else if (small && name == "master.key")
        {
            Keep(at == "config" ? "" : at.EndsWith("/config", StringComparison.Ordinal) ? at[..^"/config".Length] : at, ".env", "RAILS_MASTER_KEY", Text(from, path, Small).Trim());
        }
        if (why is null && ignore.Has(path, dir: false)) why = FolderWhy.Ignored;
        var runs = false;
        if (why is null)
        {
            var holds = small && FolderRules.MayHoldKey(path);
            var text = Text(from, path, holds ? Small : Start);
            if (FolderRules.StartsAsKey(text[..Math.Min(text.Length, Start / 2)]) || holds && FolderRules.HoldsKey(text)) why = FolderWhy.Secret;
            // Windows does not know what can run; a script says so in its first line.
            runs = text.StartsWith("#!", StringComparison.Ordinal);
        }
        if (why is not null) Left.Add(new(path, why.Value));
        // The server reads it in UTF-8 only, and refuses the whole folder for one that PowerShell wrote in UTF-16.
        else if (small && name == ".gitignore") Files.Add(new(path, from, size, Time(one.Info), Content: Encoding.UTF8.GetBytes(Text(from, path, Small))));
        else Add(new(path, from, size, Time(one.Info), runs));
    }

    private void Add(Found file)
    {
        Files.Add(file);
        Weigh(file.Path, file.Size);
        if (Files.Count % 50 == 0) { stop.ThrowIfCancellationRequested(); tell(new PackedFolder.Step.Read(Files.Count)); }
    }

    /// <summary>Counts a file, and gives up when there is more than an app is made of.</summary>
    private void Weigh(string path, long size)
    {
        Bytes += size;
        var part = path.Contains('/') ? path.Split('/')[0] : "";
        var (files, bytes) = parts.GetValueOrDefault(part);
        parts[part] = (files + 1, bytes + size);
        var heavy = Bytes > most.Bytes;
        if (!heavy && Files.Count <= most.Files) return;
        var heaviest = parts.MaxBy(p => heavy ? p.Value.Bytes : p.Value.Files).Key;
        throw new FolderProblem($"This folder holds more than {(heavy ? Format.Bytes(most.Bytes) : $"{Format.Count(most.Files)} files")}{(heaviest.Length == 0 ? "" : $", most of it in {heaviest}")}. "
            + "Drop the folder of the app itself, or name what it does not need in a .gitignore.");
    }

    private void Keep(string at, string file, string name, string value)
    {
        var rank = Array.IndexOf(Order, file.ToLowerInvariant());
        if (value.Length == 0 || rank < 0 || ranks.GetValueOrDefault((at, name)) > rank) return;
        ranks[(at, name)] = rank;
        if (!Env.TryGetValue(at, out var values)) Env[at] = values = [];
        values[name] = value;
    }

    /// <summary>A name as the archive has it, in NFC; false when it cannot be written there.</summary>
    internal static bool Named(string name, out string written)
    {
        // NTFS takes half a letter of UTF-16, and 255 letters that are more bytes than a name on Linux may have.
        try { written = name.Normalize(NormalizationForm.FormC); _ = Strict.GetByteCount(written); }
        catch (ArgumentException) { written = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)); return false; }
        return !written.Any(char.IsControl) && written.Split('\\').All(p => Encoding.UTF8.GetByteCount(p) <= 255);
    }

    private static DateTimeOffset Time(FileSystemInfo info) => DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds()));

    // Files

    private static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException;
    private static FolderProblem Unread(string path) => new($"{path} could not be read.");
    private static FolderProblem Changed(string path) => new($"{path} changed while it was read. Drop the folder again.");

    private static FileStream Open(string from) => new(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan);

    /// <summary>What went wrong with a file, for the person.</summary>
    private static FolderProblem Said(Exception e, string path) => (e.HResult & 0xFFFF) switch
    {
        // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION
        32 or 33 => new($"{path} is in use by another program. Close it there, then drop the folder again."),
        _ when e is FileNotFoundException or DirectoryNotFoundException => Changed(path),
        _ => Unread(path),
    };

    /// <summary>Whether Windows can open it. A link that WSL made is a file to Windows, and leads nowhere.</summary>
    private static bool Opens(FileSystemInfo info)
    {
        if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        try { Open(info.FullName).Dispose(); return true; }
        // ERROR_CANT_ACCESS_FILE
        catch (IOException e) when ((e.HResult & 0xFFFF) == 1920) { return false; }
        catch (Exception e) when (Unreadable(e)) { return true; } // said when it is read
    }

    /// <summary>
    /// The first bytes of a file as text, without the mark that PowerShell begins one with. A key in UTF-16 is a key too.
    /// Windows PowerShell's &gt;&gt; adds UTF-16 to a file in UTF-8 as well: without the zeros between, its letters are the same.
    /// </summary>
    private static string Text(string from, string path, int first)
    {
        try
        {
            using var file = Open(from);
            var bytes = new byte[Math.Min(first, file.Length)];
            var read = bytes.AsSpan(0, file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
            var text = read switch
            {
                [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(read[2..]),
                [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(read[2..]),
                [0xEF, 0xBB, 0xBF, ..] => Encoding.UTF8.GetString(read[3..]),
                _ => Encoding.UTF8.GetString(read),
            };
            return text.Replace("\0", "", StringComparison.Ordinal);
        }
        catch (Exception e) when (Unreadable(e)) { throw Said(e, path); }
    }

    // Packing

    public void Write(string to)
    {
        using var file = new FileStream(to, FileMode.CreateNew);
        using var gzip = new GZipStream(file, CompressionLevel.Optimal);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        long done = 0, told = 0;
        foreach (var one in Files)
        {
            stop.ThrowIfCancellationRequested();
            var entry = new PaxTarEntry(one.Link is null ? TarEntryType.RegularFile : TarEntryType.SymbolicLink, one.Path)
            {
                ModificationTime = one.Modified,
                Mode = (UnixFileMode)Convert.ToInt32(one.Link is not null ? "777" : one.Runs ? "755" : "644", 8),
            };
            if (one.Link is not null) { entry.LinkName = one.Link; tar.WriteEntry(entry); continue; }
            using var content = one.Content is not null ? new MemoryStream(one.Content) : (Stream)new Exactly(one, count =>
            {
                stop.ThrowIfCancellationRequested();
                done += count;
                if (done - told < Math.Max(1, Bytes / 200)) return;
                told = done;
                tell(new PackedFolder.Step.Pack(done, Bytes));
            });
            entry.DataStream = content;
            tar.WriteEntry(entry);
        }
    }

    /// <summary>A file with exactly as many bytes as its header says: a log that grows meanwhile is cut.</summary>
    private sealed class Exactly : Stream
    {
        private readonly Found found;
        private readonly FileStream file;
        private readonly Action<int> read;
        private long at;

        public Exactly(Found found, Action<int> read)
        {
            (this.found, this.read) = (found, read);
            try { file = Open(found.From); } catch (Exception e) when (Unreadable(e)) { throw Said(e, found.Path); }
        }

        public override int Read(Span<byte> into)
        {
            into = into[..(int)Math.Min(into.Length, found.Size - at)];
            if (into.Length == 0) return 0;
            int count;
            try { count = file.Read(into); } catch (Exception e) when (Unreadable(e)) { throw Said(e, found.Path); }
            if (count == 0) throw Changed(found.Path);
            at += count;
            read(count);
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => found.Size;
        public override long Position { get => at; set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        protected override void Dispose(bool disposing) { if (disposing) file.Dispose(); base.Dispose(disposing); }
    }
}
