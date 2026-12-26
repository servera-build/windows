using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Servera.Core.Host;

namespace Servera.Host.Tests;

public sealed class LinuxImageTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("servera-image ").FullName;
    private static readonly byte[] Whole = RandomNumberGenerator.GetBytes(300_000);

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private static string List(string digest) => $$$"""
        {"ModernDistributions":{"Ubuntu":[
          {"Name":"Ubuntu","Amd64Url":{"Url":"https://a.example/newest.wsl","Sha256":"{{{new string('a', 64)}}}"} },
          {"Name":"Ubuntu-24.04","Amd64Url":{"Url":"https://a.example/x64.wsl","Sha256":"0x{{{digest.ToUpperInvariant()}}}"},"Arm64Url":{"Url":"https://a.example/arm.wsl","Sha256":"{{{new string('b', 64)}}}"} }] } }
        """;

    [Fact]
    public void TheListIsReadForThisPc()
    {
        Assert.Equal(("https://a.example/x64.wsl", new string('c', 64)), LinuxImage.Find(List(new('c', 64)), Architecture.X64));
        Assert.Equal(("https://a.example/arm.wsl", new string('b', 64)), LinuxImage.Find(List(new('c', 64)), Architecture.Arm64));
        foreach (var bad in new[] { "", "{}", "[]", List("short"), List(new('c', 64)).Replace("https", "http") })
            Assert.Throws<HostProblem>(() => LinuxImage.Find(bad, Architecture.X64));
    }

    /// <summary>Answers from memory, and cuts the connection when it is told to.</summary>
    private sealed class Server(byte[] file, string digest, int cuts) : HttpMessageHandler
    {
        public readonly List<long?> From = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.RequestUri!.Host != "a.example") return Task.FromResult(new HttpResponseMessage { Content = new StringContent(List(digest)) });
            var from = request.Headers.Range?.Ranges.First().From;
            From.Add(from);
            var rest = file.AsSpan((int)(from ?? 0)).ToArray();
            if (rest.Length == 0) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
            var content = new StreamContent(new MemoryStream(From.Count <= cuts ? rest[..(rest.Length / 2)] : rest));
            content.Headers.ContentLength = rest.Length;
            if (from != null) content.Headers.ContentRange = new(from.Value, file.Length - 1, file.Length);
            return Task.FromResult(new HttpResponseMessage(from == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content });
        }
    }

    private static LinuxImage Image(Server server) => new(new(server), _ => Task.CompletedTask);

    [Fact]
    public async Task ADownloadGoesOnWhereItWasCut()
    {
        var server = new Server(Whole, Convert.ToHexStringLower(SHA256.HashData(Whole)), cuts: 2);
        var progress = 0.0;
        var file = await Image(server).Get(folder, done => progress = done);
        Assert.Equal(Whole, File.ReadAllBytes(file));
        Assert.Equal([null, 150_000, 225_000], server.From);
        Assert.Equal(1, progress);
        Assert.Equal([file], Directory.EnumerateFiles(folder));
        // It is there now, and not fetched again.
        Assert.Equal(file, await Image(server).Get(folder, _ => { }));
        Assert.Equal(3, server.From.Count);
    }

    [Fact]
    public async Task WhatWasDownloadedIsKeptWhenTheConnectionIsLost()
    {
        var server = new Server(Whole, Convert.ToHexStringLower(SHA256.HashData(Whole)), cuts: 5);
        Assert.Contains("is kept", (await Assert.ThrowsAsync<HostProblem>(() => Image(server).Get(folder, _ => { }))).Message, StringComparison.Ordinal);
        Assert.Equal(Whole, File.ReadAllBytes(await Image(server).Get(folder, _ => { })));
    }

    [Fact]
    public async Task AFileThatIsNotTheOneInTheListIsNotKept()
    {
        await Assert.ThrowsAsync<HostProblem>(() => Image(new(Whole, new string('c', 64), cuts: 0)).Get(folder, _ => { }));
        Assert.Empty(Directory.EnumerateFiles(folder));
    }

    [Fact]
    public void AClosedLinuxHasOurSettingsAndTheRestAsItWas()
    {
        var (from, to) = (Path.Combine(folder, "from.wsl"), Path.Combine(folder, "to.tar.gz"));
        var name = "usr/share/" + new string('n', 150);
        using (var gzip = new GZipStream(File.Create(from), CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "etc/wsl.conf") { DataStream = new MemoryStream("[boot]\n"u8.ToArray()) });
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name, new Dictionary<string, string> { ["SCHILY.xattr.security.capability"] = "kept" }) { DataStream = new MemoryStream(Whole), Uid = 1000, Mode = (UnixFileMode)0b100_111_101_101 });
            tar.WriteEntry(new GnuTarEntry(TarEntryType.SymbolicLink, "bin") { LinkName = "usr/bin" });
        }
        LinuxImage.Close(from, to);

        static byte[] Unpacked(string file) { using var gzip = new GZipStream(File.OpenRead(file), CompressionMode.Decompress); using var all = new MemoryStream(); gzip.CopyTo(all); return all.ToArray(); }
        var (before, after) = (Unpacked(from), Unpacked(to));
        Assert.Equal(before[..^1024], after[..(before.Length - 1024)]);

        var last = new Dictionary<string, (string Text, string Link, TarEntryType Type)>();
        using var read = new TarReader(new MemoryStream(after));
        while (read.GetNextEntry(copyData: true) is { } entry)
            last[entry.Name] = (entry.DataStream == null ? "" : new StreamReader(entry.DataStream, Encoding.Latin1).ReadToEnd(), entry.LinkName, entry.EntryType);
        Assert.Contains("[automount]\nenabled=false", last["etc/wsl.conf"].Text, StringComparison.Ordinal);
        Assert.Contains("[interop]\nenabled=false", last["etc/wsl.conf"].Text, StringComparison.Ordinal);
        Assert.Contains("systemd=true", last["etc/wsl.conf"].Text, StringComparison.Ordinal);
        Assert.Contains("[shortcut]\nenabled=false", last["etc/wsl-distribution.conf"].Text, StringComparison.Ordinal);
        Assert.Equal(("", "/dev/null", TarEntryType.SymbolicLink), last["etc/systemd/system/systemd-timesyncd.service"]);
        Assert.Equal(Whole.Length, last[name].Text.Length);
        Assert.Equal("usr/bin", last["bin"].Link);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileThatIsNoLinuxIsSaid(bool gzipped)
    {
        var from = Path.Combine(folder, "from.wsl");
        using (Stream file = gzipped ? new GZipStream(File.Create(from), CompressionLevel.Fastest) : File.Create(from)) file.Write(Whole);
        Assert.Throws<HostProblem>(() => LinuxImage.Close(from, Path.Combine(folder, "to")));
    }
}

public class PlaceTests
{
    [Fact]
    public void OnlyTheFolderSaysThatALinuxIsOurs()
    {
        var place = HostPlace.Of();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal((Path.Combine(home, ".servera"), "Servera Host"), (place.Folder, place.Task));
        Assert.True(place.Holds(Path.Combine(home, ".servera", "linux")));
        Assert.True(place.Holds(@"\\?\" + Path.Combine(home, ".SERVERA", "Linux") + "\\"));
        foreach (var other in new[] { null, "", home, Path.Combine(home, ".servera"), Path.Combine(home, ".servera", "linux2"), Path.Combine(home, ".servera-test", "linux") })
            Assert.False(place.Holds(other), other);
        foreach (var bad in new[] { "", "..", "a b", "a\\b", "--shutdown", "a\"" }) Assert.Throws<ArgumentException>(() => HostPlace.Of(bad));
    }

    [Theory]
    [InlineData("DESKTOP-4F2", "desktop-4f2")]
    [InlineData("Ümit's PC", "mitspc")]
    [InlineData("--", "pc")]
    [InlineData("a; rm -rf /", "arm-rf")]
    [InlineData(null, "pc")]
    public void ANameIsOneTheInstallerTakes(string? name, string node) => Assert.Equal(node, HostService.NameOf(name));

    /// <summary>The Task Scheduler's own defaults end a server after three days, and on battery.</summary>
    [Fact]
    public void TheTaskKeepsAServerRunning()
    {
        var task = XDocument.Parse(SignIn.Task(@"C:\Users\a & b\ServeraHost.exe", "serve", @"PC\a & b")).Descendants().Where(e => !e.HasElements).ToLookup(e => e.Name.LocalName, e => e.Value);
        Assert.Equal((@"C:\Users\a & b\ServeraHost.exe", "serve"), (task["Command"].Single(), task["Arguments"].Single()));
        Assert.Equal(("PT0S", "false", "false", "IgnoreNew", "LeastPrivilege"), (task["ExecutionTimeLimit"].Single(), task["DisallowStartIfOnBatteries"].Single(), task["StopIfGoingOnBatteries"].Single(), task["MultipleInstancesPolicy"].Single(), task["RunLevel"].Single()));
        // It is back a minute after it ended, whatever ended it.
        Assert.Equal("PT1M", task["Interval"].Single());
        Assert.All(task["UserId"], user => Assert.Equal(@"PC\a & b", user));
    }
}

/// <summary>What asks Windows itself, on whatever PC the tests run.</summary>
public class PcTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::1", true)]
    [InlineData("::", true)]
    [InlineData("127.0.0.1", false)]
    public void WhoHasAPortIsKnown(string address, bool listens)
    {
        using var pc = new Pc();
        using var socket = new TcpListener(IPAddress.Parse(address), 0);
        socket.Start();
        var port = ((IPEndPoint)socket.LocalEndpoint).Port;
        if (!listens) socket.Stop();
        Assert.Equal(listens ? Pc.Called(Environment.ProcessPath is { } path ? Path.GetFileNameWithoutExtension(path) : "") : null, pc.Holder(port));
    }

    [Fact]
    public void ThePcIsKeptAwakeAndLetGo()
    {
        using var pc = new Pc();
        pc.KeepAwake(true);
        pc.KeepAwake(true);
        pc.KeepAwake(false);
        Assert.True(pc.FreeBytes(Path.GetTempPath()) > 0);
    }
}

public class PipeTests
{
    private static string Name => $"servera-test-{Guid.NewGuid():N}";

    [Fact]
    public async Task ManyMayAskAndOneAnswers()
    {
        var name = Name;
        using var stop = new CancellationTokenSource();
        var serving = HostPipe.Serve(name, async request =>
        {
            await Task.Delay(20);
            return new() { Error = request.Call.ToString(), File = new string('x', 100_000) };
        }, stop.Token);
        var replies = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => HostPipe.Ask(name, new() { Call = HostCall.Look }, TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken)));
        Assert.All(replies, r => Assert.Equal(("Look", 100_000), (r!.Error, r.File!.Length)));
        // A second helper sees that it is one too many.
        await Assert.ThrowsAnyAsync<Exception>(() => HostPipe.Serve(name, _ => Task.FromResult(new HostReply()), stop.Token));
        stop.Cancel();
        await serving;
        Assert.Null(await HostPipe.Ask(name, new() { Call = HostCall.Look }, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }
}
