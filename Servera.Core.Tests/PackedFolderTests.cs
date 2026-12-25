using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Servera.Core.Folder;

namespace Servera.Core.Tests;

/// <summary>The dashboard's cases of packing (web/src/lib/pack.test.ts), and Windows' own, on real folders and archives. Making links needs Developer Mode or an administrator.</summary>
public sealed class PackedFolderTests : IDisposable
{
    private const string Key = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3Bl";
    private readonly string root = Directory.CreateTempSubdirectory("servera-").FullName;
    private string Room => Path.Combine(root, "room");

    /// <summary>Windows' own command takes junctions and names with a dot at the end, which .NET's does not together.</summary>
    public void Dispose() => Command($@"rd /s /q ""\\?\{root}""");

    /// <summary>Makes a folder of files: their paths and what is in them.</summary>
    private string Made(string name, params (string Path, string Text)[] files)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        foreach (var (path, text) in files)
        {
            // As they are: a name may end with a dot or a space.
            var to = $@"\\?\{folder}\{path.Replace('/', '\\')}";
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.WriteAllText(to, text);
        }
        return folder;
    }

    private PackedFolder Pack(string folder, PackedFolder.Limits? most = null, Action<PackedFolder.Step>? tell = null, CancellationTokenSource? stop = null) =>
        PackedFolder.Pack([folder], "shop", Room, most, tell, stop?.Token ?? TestContext.Current.CancellationToken);

    private string Refusal(string folder, PackedFolder.Limits? most = null, Action<PackedFolder.Step>? tell = null)
    {
        var said = Assert.Throws<FolderProblem>(() => Pack(folder, most, tell)).Message;
        Assert.Empty(Left());
        return said;
    }

    private string[] Left() => Directory.Exists(Room) ? Directory.GetFiles(Room) : [];

    private sealed record Entry(string Text, string Link, UnixFileMode Mode);

    private static List<(string Name, Entry Entry)> Unpack(PackedFolder packed)
    {
        using var tar = new TarReader(new GZipStream(File.OpenRead(packed.File), CompressionMode.Decompress));
        var entries = new List<(string, Entry)>();
        while (tar.GetNextEntry() is { } entry)
        {
            Assert.True(entry.EntryType is TarEntryType.RegularFile or TarEntryType.SymbolicLink);
            entries.Add((entry.Name, new(entry.DataStream is null ? "" : new StreamReader(entry.DataStream).ReadToEnd(), entry.LinkName, entry.Mode)));
        }
        return entries;
    }

    private static Dictionary<string, string> Texts(PackedFolder packed) => Unpack(packed).ToDictionary(e => e.Name, e => e.Entry.Text);
    private static Dictionary<string, string> Links(PackedFolder packed) => Unpack(packed).Where(e => e.Entry.Link.Length > 0).ToDictionary(e => e.Name, e => e.Entry.Link);
    private static Dictionary<string, FolderWhy> Stayed(PackedFolder packed) => packed.Left.ToDictionary(l => l.Path, l => l.Why);

    private static void Junction(string at, string to) => Command($@"mklink /J ""{at}"" ""{to}""");

    private static void Command(string line)
    {
        using var command = Process.Start(new ProcessStartInfo("cmd.exe", $"/c {line}") { RedirectStandardOutput = true })!;
        command.WaitForExit();
        Assert.Equal(0, command.ExitCode);
    }

    [Fact]
    public void PacksWhatAnAppIsMadeOfAndSaysWhatStayed()
    {
        var folder = new string('a', 60);
        var file = new string('b', 60) + ".txt";
        var made = Made("made",
            ("package.json", "{}"), ("index.js", "listen()"), (".gitignore", "uploads/\r\n*.log\r\n"), ("debug.log", "x"),
            ("uploads/a.png", "x"), ("node_modules/express/index.js", "x"), (".git/HEAD", "x"), ("Thumbs.db", "x"), ("desktop.ini", "x"),
            (".env", "STRIPE_KEY=sk_live_1\r\nPORT=4000\r\nDATABASE_URL=\"postgres://u:p@db.example.com/shop\"\r\n"),
            (".env.local", "STRIPE_KEY=sk_test_2\n"), (".env.development", "STRIPE_KEY=sk_dev\nDEV_ONLY=1\n"), (".env.example", "STRIPE_KEY=\n"),
            ("config/master.key", "abc\n"), ("config/cert.pem", "-----BEGIN CERTIFICATE-----"), ("config/key.pem", "-----BEGIN PRIVATE KEY-----"), ("config/deploy_key", Key),
            ("env/pyvenv.cfg", "x"), ("env/bin/python", "x"), ($"{folder}/{file}", "long"), ("günlük.txt", "accents"), ("zero.txt", ""), ("run.sh", "#!/bin/sh\n"));
        Directory.CreateDirectory(Path.Combine(made, "empty"));
        File.SetAttributes(Path.Combine(made, ".git"), FileAttributes.Hidden | FileAttributes.Directory);
        File.SetAttributes(Path.Combine(made, "index.js"), FileAttributes.Hidden | FileAttributes.System);
        var told = new List<PackedFolder.Step>();

        using var packed = Pack(made, tell: told.Add);

        Assert.Equivalent(new Dictionary<string, string>
        {
            ["package.json"] = "{}", ["index.js"] = "listen()", [".gitignore"] = "uploads/\r\n*.log\r\n",
            [".env"] = "STRIPE_KEY=[kept]\nPORT=4000\nDATABASE_URL=postgres://\n", [".env.local"] = "STRIPE_KEY=[kept]\n",
            [".env.development"] = "STRIPE_KEY=[kept]\nDEV_ONLY=1\n", [".env.example"] = "STRIPE_KEY=\n",
            ["config/cert.pem"] = "-----BEGIN CERTIFICATE-----", [$"{folder}/{file}"] = "long", ["günlük.txt"] = "accents", ["zero.txt"] = "", ["run.sh"] = "#!/bin/sh\n",
        }, Texts(packed), strict: true);
        Assert.Equivalent(new Dictionary<string, FolderWhy>
        {
            [".env"] = FolderWhy.Secret, [".env.local"] = FolderWhy.Secret, [".env.development"] = FolderWhy.Secret, [".git/"] = FolderWhy.History,
            ["config/deploy_key"] = FolderWhy.Secret, ["config/key.pem"] = FolderWhy.Secret, ["config/master.key"] = FolderWhy.Secret,
            ["debug.log"] = FolderWhy.Ignored, ["env/"] = FolderWhy.Installed, ["node_modules/"] = FolderWhy.Installed, ["uploads/"] = FolderWhy.Ignored,
        }, Stayed(packed), strict: true);
        Assert.Equal(new() { ["STRIPE_KEY"] = "sk_test_2", ["PORT"] = "4000", ["DATABASE_URL"] = "postgres://u:p@db.example.com/shop", ["RAILS_MASTER_KEY"] = "abc" }, packed.Env[""]);
        var modes = Unpack(packed).ToDictionary(e => e.Name, e => Convert.ToString((int)e.Entry.Mode, 8));
        Assert.Equal(("755", "644"), (modes["run.sh"], modes["index.js"]));
        Assert.Equal(("shop", modes.Count, "application/gzip"), (packed.Name, packed.Files, packed.Type));
        Assert.Contains(told, t => t is PackedFolder.Step.Pack);
    }

    /// <summary>Two names that a Mac writes with their accents apart, and an order in which UTF-16 and UTF-8 differ.</summary>
    [Fact]
    public void WritesNamesInNfcSortedByBytes()
    {
        var made = Made("made", ("u\u0308ber.txt", "x"), ("\U0001F600.txt", "x"), ("\uFF5E.txt", "x"), ("b/z.txt", "x"), ("B.txt", "x"), ("a.txt", "x"));
        using var packed = Pack(made);
        Assert.Equal(["B.txt", "a.txt", "b/z.txt", "\u00FCber.txt", "\uFF5E.txt", "\U0001F600.txt"], Unpack(packed).Select(e => e.Name));
    }

    [Fact]
    public void LinksThatLeadOutStayBehind()
    {
        Made("outside", ("secret.txt", "x"));
        Made("made-old", ("secret.txt", "x"));
        var made = Made("made", ("index.js", "x"), ("lib/a/b.js", "x"), ("web/page.html", "x"));
        string At(string path) => Path.Combine(made, path);
        Junction(At("web/lib"), At("lib"));
        Junction(At("out"), Path.Combine(root, "outside"));
        Junction(At("old"), Path.Combine(root, "made-old"));
        File.CreateSymbolicLink(At("disk"), @"\\?\Volume{00000000-0000-0000-0000-000000000000}\x");
        File.CreateSymbolicLink(At("web/index.js"), @"..\index.js");
        File.CreateSymbolicLink(At("whole.js"), At("index.js"));
        File.CreateSymbolicLink(At("up.txt"), @"..\outside\secret.txt");
        File.CreateSymbolicLink(At("web/round.txt"), @"..\lib\..\..\outside\secret.txt");
        File.CreateSymbolicLink(At("share.txt"), @"\\localhost\c$\secret.txt");
        File.CreateSymbolicLink(At(".env"), @"index.js");
        Directory.CreateSymbolicLink(At("lib/self"), @"..");

        using var packed = Pack(made);

        Assert.Equivalent(new Dictionary<string, string> { ["lib/self"] = "..", ["web/index.js"] = "../index.js", ["web/lib"] = "../lib", ["whole.js"] = "index.js" }, Links(packed), strict: true);
        Assert.Equivalent(new Dictionary<string, FolderWhy>
        {
            [".env"] = FolderWhy.Secret, ["disk"] = FolderWhy.Link, ["old"] = FolderWhy.Link, ["out"] = FolderWhy.Link, ["share.txt"] = FolderWhy.Link, ["up.txt"] = FolderWhy.Link, ["web/round.txt"] = FolderWhy.Link,
        }, Stayed(packed), strict: true);
        Assert.Equal(7, packed.Files);
    }

    /// <summary>What was dropped is what the person chose, also when it is a junction.</summary>
    [Fact]
    public void FollowsAJunctionThatWasDropped()
    {
        var made = Made("made", ("index.js", "x"), ("lib/a.js", "x"));
        var dropped = Path.Combine(root, "dropped");
        Junction(dropped, made);
        Junction(Path.Combine(made, "one"), Path.Combine(dropped, "lib"));
        Junction(Path.Combine(made, "two"), Path.Combine(made, "lib"));
        using var packed = Pack(dropped);
        Assert.Equal(["index.js", "lib/a.js", "one", "two"], Unpack(packed).Select(e => e.Name));
        Assert.Equal(["lib", "lib"], Links(packed).Values);
    }

    /// <summary>WSL's <c>ln -s</c> makes a file that no Windows program can open.</summary>
    [Fact]
    public void ALinkOfWslStaysBehind()
    {
        var made = Made("made", ("index.js", "x"), ("current", ""));
        WslLink(Path.Combine(made, "current"), "index.js");
        using var packed = Pack(made);
        Assert.Equal(["index.js"], Texts(packed).Keys);
        Assert.Equal([new("current", FolderWhy.Link)], packed.Left);
    }

    /// <summary>Without care, Windows opens ".env" for ".env." and ".env ", and nothing at all for "notes.".</summary>
    [Fact]
    public void ReadsNamesThatWindowsWouldChange()
    {
        var made = Made("made", ("a", "without"), ("a.", "dot"), ("a ", "space"), (".env.", "KEY=1"), (".env ", "KEY=1"), (".env.example.", "SAMPLE=abc"), (".npmrc.", "//registry.npmjs.org/:_authToken=KEY=1"), ("aux.js", "x"), (string.Join('/', Enumerable.Repeat(new string('d', 60), 6)) + "/deep.js", "x"));
        using var packed = Pack(made);
        var files = Texts(packed);
        Assert.Equal(("without", "dot", "space", "x"), (files["a"], files["a."], files["a "], files["aux.js"]));
        Assert.Contains(files.Keys, k => k.EndsWith("/deep.js", StringComparison.Ordinal));
        Assert.Equal(("KEY=[kept]\n", "KEY=[kept]\n", "SAMPLE=abc"), (files[".env."], files[".env "], files[".env.example."]));
        Assert.DoesNotContain(files.Values, v => v.Contains("KEY=1", StringComparison.Ordinal));
    }

    /// <summary>The same for what was dropped, and for where a link leads.</summary>
    [Fact]
    public void TakesTheFolderThatWasDroppedAndNotTheOneBesideIt()
    {
        var beside = Made("app", ("wrong.js", "x"));
        Directory.CreateDirectory($@"\\?\{beside}.");
        foreach (var name in (string[])["index.js", "a", "a."]) File.WriteAllText($@"\\?\{beside}.\{name}", "x");
        File.CreateSymbolicLink($@"\\?\{beside}.\link", "a.");
        File.CreateSymbolicLink($@"\\?\{beside}.\whole", $@"\\?\{beside}.\a.");
        foreach (var dropped in (string[])[beside + ".", beside + @".\", beside.Replace('\\', '/') + "."])
        {
            using var packed = Pack(dropped);
            Assert.Equal(["a", "a.", "index.js", "link", "whole"], Unpack(packed).Select(e => e.Name));
            Assert.Equal(["a.", "a."], Links(packed).Values);
        }
    }

    [Fact]
    public void ANameThatIsThereTwiceInNfcIsPackedOnce()
    {
        using var packed = Pack(Made("made", ("\u00FC.txt", "x"), ("u\u0308.txt", "x")));
        Assert.Equal(["\u00FC.txt"], Texts(packed).Keys);
        Assert.Equal([new("\u00FC.txt", FolderWhy.Name)], packed.Left);
    }

    [Fact]
    public void ANameThatCannotBeWrittenStaysBehind()
    {
        var made = Made("made", ("index.js", "x"), ("half\uD800.txt", "x"), (new string('\u8A9E', 100), "x"));
        using var packed = Pack(made);
        Assert.Equal(["index.js"], Texts(packed).Keys);
        Assert.Equal([FolderWhy.Name, FolderWhy.Name], packed.Left.Select(l => l.Why));
    }

    /// <summary>Windows PowerShell writes UTF-16 with <c>&gt;</c>.</summary>
    [Fact]
    public void FindsSecretsInUtf16()
    {
        var made = Made("made", ("index.js", "x"));
        File.WriteAllText(Path.Combine(made, "deploy"), Key, Encoding.Unicode);
        File.WriteAllText(Path.Combine(made, "other"), Key, Encoding.BigEndianUnicode);
        File.WriteAllText(Path.Combine(made, "account.json"), "{\"type\":\"service_account\",\"private_key\": \"x\"}", Encoding.Unicode);
        File.WriteAllText(Path.Combine(made, ".env"), "TOKEN=abc\r\nPORT=80\r\n", Encoding.Unicode);
        using var packed = Pack(made);
        Assert.Equivalent(new Dictionary<string, string> { [".env"] = "TOKEN=[kept]\nPORT=80\n", ["index.js"] = "x" }, Texts(packed), strict: true);
        Assert.Equal("abc", packed.Env[""]["TOKEN"]);
        Assert.Equal([".env", "account.json", "deploy", "other"], packed.Left.Select(l => l.Path));
    }

    /// <summary>The server refuses a folder whose .gitignore is not in UTF-8.</summary>
    [Fact]
    public void SendsAnIgnoreFileInUtf8()
    {
        var made = Made("made", ("index.js", "x"), ("notes.txt", "x"), ("draft.txt", "x"));
        File.WriteAllText(Path.Combine(made, ".gitignore"), "notes.txt\r\n", Encoding.Unicode);
        File.WriteAllText(Path.Combine(made, ".serveraignore"), "draft.txt\r\n", Encoding.BigEndianUnicode);
        using var packed = Pack(made);
        Assert.Equal(["draft.txt", "notes.txt"], packed.Left.Select(l => l.Path));
        // Its bytes: a StreamReader would read UTF-16 as well.
        using var tar = new TarReader(new GZipStream(File.OpenRead(packed.File), CompressionMode.Decompress));
        var sent = tar.GetNextEntry()!;
        Assert.Equal(".gitignore", sent.Name);
        var bytes = new byte[sent.Length];
        sent.DataStream!.ReadExactly(bytes);
        Assert.Equal("notes.txt\r\n"u8.ToArray(), bytes);
    }

    /// <summary>Windows PowerShell's <c>echo notes.txt >> .gitignore</c> adds UTF-16 to a file in UTF-8, without a mark.</summary>
    [Fact]
    public void ReadsLinesThatPowerShellAdded()
    {
        var made = Made("made", ("index.js", "x"), ("a.log", "x"), ("notes.txt", "x"), ("draft.txt", "x"), (".gitignore", "*.log\n"), (".serveraignore", "# mine\n"), (".env", "PORT=80\n"));
        foreach (var (file, line) in ((string, string)[])[(".gitignore", "notes.txt\r\n"), (".serveraignore", "draft.txt\r\n"), (".env", "TOKEN=abc\r\n")])
            File.AppendAllBytes(Path.Combine(made, file), Encoding.Unicode.GetBytes(line));
        using var packed = Pack(made);
        Assert.Equivalent(new Dictionary<string, string> { [".env"] = "PORT=80\nTOKEN=[kept]\n", [".gitignore"] = "*.log\nnotes.txt\r\n", ["index.js"] = "x" }, Texts(packed), strict: true);
        Assert.Equal("abc", packed.Env[""]["TOKEN"]);
        Assert.Equal([".env", "a.log", "draft.txt", "notes.txt"], packed.Left.Select(l => l.Path));
    }

    /// <summary>A stick or a drive of its own: Windows says nothing about where it leads.</summary>
    [Fact]
    public void TakesAWholeDrive()
    {
        var made = Made("made", ("index.js", "x"));
        var drive = Enumerable.Range('G', 'Z' - 'G' + 1).Select(c => $"{(char)c}:").First(d => !Directory.Exists(d + @"\"));
        Command($@"subst {drive} ""{made}""");
        try { using var packed = Pack(drive + @"\"); Assert.Equal(["index.js"], Texts(packed).Keys); }
        finally { Command($"subst {drive} /d"); }
    }

    /// <summary>And a mark at the beginning of UTF-8, with <c>Out-File -Encoding utf8</c>.</summary>
    [Fact]
    public void FindsSecretsBehindAByteOrderMark()
    {
        var made = Made("made");
        var marked = new UTF8Encoding(true);
        File.WriteAllText(Path.Combine(made, "deploy"), Key, marked);
        File.WriteAllText(Path.Combine(made, "start"), "#!/bin/sh\n", marked);
        File.WriteAllText(Path.Combine(made, ".env"), "TOKEN=abc\r\n", marked);
        using var packed = Pack(made);
        Assert.Equal([".env", "start"], Texts(packed).Keys);
        Assert.Equal("TOKEN=[kept]\n", Texts(packed)[".env"]);
        Assert.Equal([".env", "deploy"], packed.Left.Select(l => l.Path));
    }

    [Fact]
    public void SaysThatThereIsNowhereToPackIt()
    {
        var made = Made("made", ("index.js", "x"));
        var file = Path.Combine(made, "index.js");
        Assert.Equal("It could not be packed.", Assert.Throws<FolderProblem>(() => PackedFolder.Pack([made], "shop", file, stop: TestContext.Current.CancellationToken)).Message);
    }

    [Fact]
    public void ReadsAFileThatAnotherProgramWrites()
    {
        var made = Made("made", ("server.txt", "one\n"));
        using var other = new FileStream(Path.Combine(made, "server.txt"), FileMode.Append, FileAccess.Write, FileShare.Read);
        other.Write("two\n"u8);
        other.Flush();
        using var packed = Pack(made);
        Assert.Equal("one\ntwo\n", Texts(packed)["server.txt"]);
    }

    [Fact]
    public void SaysThatAFileIsInUse()
    {
        var made = Made("made", ("data/shop.mdf", "x"));
        using var other = new FileStream(Path.Combine(made, "data/shop.mdf"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal("data/shop.mdf is in use by another program. Close it there, then drop the folder again.", Refusal(made));
    }

    /// <summary>One that shrinks while the folder is packed is said, and no half archive stays.</summary>
    [Fact]
    public void SaysThatAFileChanged()
    {
        var made = Made("made", ("a.txt", "x"), ("b.txt", "long"));
        Assert.Equal("b.txt changed while it was read. Drop the folder again.", Refusal(made, tell: _ => File.WriteAllText(Path.Combine(made, "b.txt"), "x")));
    }

    [Fact]
    public void CutsAFileThatGrows()
    {
        var made = Made("made", ("a.txt", "x"), ("b.txt", "long"));
        using var packed = Pack(made, tell: _ => File.WriteAllText(Path.Combine(made, "b.txt"), "longer"));
        Assert.Equal("long", Texts(packed)["b.txt"]);
    }

    [Fact]
    public void PacksALargeFileWholeAndCleansUp()
    {
        var packed = Pack(Made("made", ("big.txt", new string('x', 9_000_001))));
        Assert.Equal(9_000_001, Texts(packed)["big.txt"].Length);
        packed.Dispose();
        Assert.Empty(Left());
    }

    [Fact]
    public void GivesUpOnMoreThanAnApp()
    {
        Assert.StartsWith("This folder holds more than 3 files, most of it in videos. ", Refusal(Made("many", ("a.js", ""), ("videos/a", ""), ("videos/b", ""), ("videos/c", "")), new(Files: 3)));
        Assert.StartsWith("This folder holds more than 10 B. ", Refusal(Made("heavy", ("a.js", new string('x', 11))), new(Bytes: 10)));
        Assert.Equal("There are folders within folders more than 2 deep in a.", Refusal(Made("deep", ("a/b/c/d.js", "")), new(Depth: 2)));
        Assert.Equal("gone could not be read.", Refusal(Path.Combine(root, "gone")));
    }

    [Fact]
    public void SaysAtOnceThatAnAlbumIsNotAnApp()
    {
        var made = Made("made", ("a.JPG", ""));
        using (var picture = File.OpenWrite(Path.Combine(made, "a.JPG"))) picture.SetLength(30 << 20);
        Assert.Contains("only pictures", Refusal(made));
    }

    [Fact]
    public void TakesSeveralThingsWithoutAFolder()
    {
        var made = Made("made", ("index.html", "<p>"), ("css/site.css", "p {}"), ("other.txt", "no"));
        File.CreateSymbolicLink(Path.Combine(made, "css", "page"), @"..\index.html");
        File.CreateSymbolicLink(Path.Combine(made, "css", "other"), @"..\other.txt");
        using var packed = PackedFolder.Pack([Path.Combine(made, "index.html"), Path.Combine(made, "css") + @"\"], "website", Room, stop: TestContext.Current.CancellationToken);
        Assert.Equivalent(new Dictionary<string, string> { ["index.html"] = "<p>", ["css/site.css"] = "p {}", ["css/page"] = "" }, Texts(packed), strict: true);
        Assert.Equal("../index.html", Links(packed)["css/page"]);
        Assert.Equal([new("css/other", FolderWhy.Link)], packed.Left);
    }

    [Fact]
    public void StopsWhenItIsToldTo()
    {
        using var stop = new CancellationTokenSource();
        var made = Made("made", ("a.txt", "x"), ("b.txt", "x"));
        Assert.ThrowsAny<OperationCanceledException>(() => Pack(made, tell: _ => stop.Cancel(), stop: stop));
        Assert.Empty(Left());
    }

    [Fact]
    public void TakesAnArchiveAsItIs()
    {
        var zip = Path.Combine(Made("made", ("Shop.ZIP", "PK")), "Shop.ZIP");
        using (var packed = PackedFolder.Archive(zip)) Assert.Equal(("Shop", "application/zip", zip, 2, 0), (packed.Name, packed.Type, packed.File, packed.Bytes, packed.Files));
        Assert.True(File.Exists(zip));
        Assert.Equal(".tar.gz", PackedFolder.Ending("a.TAR.GZ"));
        Assert.Null(PackedFolder.Ending("a.rar"));
    }

    /// <summary>Turns a file into a link as WSL makes one (IO_REPARSE_TAG_LX_SYMLINK).</summary>
    private static unsafe void WslLink(string path, string to)
    {
        const uint tag = 0xA000001D, write = 0x40000000, openExisting = 3, openReparsePoint = 0x00200000, setReparsePoint = 0x000900A4;
        byte[] data = [2, 0, 0, 0, .. Encoding.UTF8.GetBytes(to)];
        byte[] buffer = [.. BitConverter.GetBytes(tag), .. BitConverter.GetBytes((ushort)data.Length), 0, 0, .. data];
        using var file = CreateFile(path, write, 0, null, openExisting, openReparsePoint, 0);
        fixed (byte* from = buffer)
        {
            uint count;
            Assert.True(DeviceIoControl(file, setReparsePoint, from, (uint)buffer.Length, null, 0, &count, null), Marshal.GetLastPInvokeErrorMessage());
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern unsafe SafeFileHandle CreateFile(string path, uint access, uint share, void* security, uint how, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle file, uint code, void* from, uint fromSize, void* to, uint toSize, uint* count, void* overlapped);
}
