using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Servera.Host;

/// <summary>A step that cannot go on, in a sentence for the person.</summary>
public sealed class HostProblem(string message) : Exception(message);

/// <summary>Where the Linux comes from. The tests put one of their own here.</summary>
public interface ILinuxImage
{
    /// <summary>Downloads and checks it, and returns the file. What an earlier try left is continued.</summary>
    Task<string> Get(string folder, Action<double> progress);
}

/// <summary>
/// Ubuntu, by the list wsl.exe itself installs from: the address and the SHA-256 of the newest file are in it, so nothing here
/// grows old. Ubuntu moves a file away when a newer one is out.
/// </summary>
public sealed class LinuxImage(HttpClient http, Func<TimeSpan, Task> wait) : ILinuxImage
{
    public const string List = "https://raw.githubusercontent.com/microsoft/WSL/master/distributions/DistributionInfo.json";
    private const string Ubuntu = "Ubuntu-24.04";

    public async Task<string> Get(string folder, Action<double> progress)
    {
        var (url, digest) = Find(await Tries(() => http.GetStringAsync(List, Soon())), RuntimeInformation.OSArchitecture);
        // A name of its own for each file, so that what is left of one is never continued with another.
        var file = Path.Combine(folder, $"linux-{digest[..12]}.wsl");
        if (File.Exists(file)) return file;
        var part = file + ".part";
        await Tries(async () => { await Download(url, part, progress); return true; });
        string found;
        await using (var read = File.OpenRead(part)) found = Convert.ToHexStringLower(await SHA256.HashDataAsync(read));
        if (found != digest)
        {
            File.Delete(part);
            throw new HostProblem("Linux did not arrive whole, and is downloaded again.");
        }
        File.Move(part, file);
        return file;
    }

    public static (string Url, string Digest) Find(string list, Architecture architecture)
    {
        try
        {
            using var json = JsonDocument.Parse(list);
            foreach (var one in json.RootElement.GetProperty("ModernDistributions").GetProperty("Ubuntu").EnumerateArray())
            {
                if (one.GetProperty("Name").GetString() != Ubuntu) continue;
                var file = one.GetProperty(architecture == Architecture.Arm64 ? "Arm64Url" : "Amd64Url");
                var (url, digest) = (file.GetProperty("Url").GetString()!, file.GetProperty("Sha256").GetString()!.ToLowerInvariant().Replace("0x", ""));
                if (url.StartsWith("https://", StringComparison.Ordinal) && digest.Length == 64 && digest.All(char.IsAsciiHexDigit)) return (url, digest);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        throw new HostProblem("The list of Linux files could not be read.");
    }

    private static CancellationToken Soon() => new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token;

    private async Task<T> Tries<T>(Func<Task<T>> once)
    {
        foreach (var pause in new[] { 2, 5, 10, 20, 0 })
        {
            try { return await once(); }
            catch (Exception e) when ((e is HttpRequestException or OperationCanceledException) && pause > 0) { await wait(TimeSpan.FromSeconds(pause)); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        }
        throw new HostProblem("The connection was lost. What was downloaded is kept.");
    }

    /// <summary>Continues the file where an earlier try left it.</summary>
    private async Task Download(string url, string part, Action<double> progress)
    {
        await using var file = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        file.Seek(0, SeekOrigin.End);
        using var ask = new HttpRequestMessage(HttpMethod.Get, url);
        if (file.Length > 0) ask.Headers.Range = new(file.Length, null);
        using var answer = await http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, Soon());
        switch (answer.StatusCode)
        {
            case HttpStatusCode.RequestedRangeNotSatisfiable: return; // it is whole, or too long, which its digest tells
            case HttpStatusCode.PartialContent when answer.Content.Headers.ContentRange?.From == file.Length: break;
            case HttpStatusCode.OK: file.SetLength(0); break; // from the start, whatever was asked for
            case HttpStatusCode.PartialContent: file.SetLength(0); throw new HttpRequestException("an answer for another part of the file");
            default: throw new HttpRequestException($"HTTP {(int)answer.StatusCode}");
        }
        var whole = file.Length + answer.Content.Headers.ContentLength;
        await using var from = await answer.Content.ReadAsStreamAsync();
        var buffer = new byte[1 << 16];
        while (true)
        {
            using var silent = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            int count;
            try { count = await from.ReadAsync(buffer, silent.Token); }
            catch (IOException e) { throw new HttpRequestException(e.Message); } // of the network, not of the disk
            if (count == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, count));
            if (whole > 0) progress(Math.Min(1, (double)file.Length / whole.Value));
        }
        if (whole != null && file.Length != whole) throw new HttpRequestException("it ended early");
    }

    // Closing it

    /// <summary>
    /// What our Linux has from its very first start on. WSL reads these while it installs a distribution or when it starts, so
    /// after that is too late: nothing of Windows is open in it, and it is not in the Start menu or in Terminal. Of the two
    /// clocks, WSL's own stays (WSL#42426).
    /// </summary>
    private static readonly (string Path, string? Text, string? Link)[] Ours =
    [
        ("etc/wsl.conf", "# Written by Servera Host.\n[boot]\nsystemd=true\n\n[automount]\nenabled=false\nmountFsTab=false\n\n[interop]\nenabled=false\nappendWindowsPath=false\n\n[user]\ndefault=root\n", null),
        ("etc/wsl-distribution.conf", "# Written by Servera Host.\n[shortcut]\nenabled=false\n\n[windowsterminal]\nenabled=false\n", null),
        ("etc/systemd/system/systemd-timesyncd.service", null, "/dev/null"),
    ];

    /// <summary>
    /// Copies a .wsl file, a gzipped tar, and puts our own settings after its last entry: of two entries with one name the last
    /// one counts. Everything before stays as it is, byte for byte, with owners, rights and capabilities.
    /// </summary>
    public static void Close(string from, string to)
    {
        try
        {
            using var tar = new GZipStream(File.OpenRead(from), CompressionMode.Decompress);
            using var closed = new GZipStream(File.Create(to), CompressionLevel.Fastest);
            var head = new byte[512];
            var buffer = new byte[1 << 16];
            while (true)
            {
                tar.ReadExactly(head);
                if (!head.AsSpan().ContainsAnyExcept((byte)0)) break; // the end of a tar is empty
                if (!head.AsSpan(257, 5).SequenceEqual("ustar"u8)) throw new InvalidDataException("not a tar");
                closed.Write(head);
                for (var left = (Size(head) + 511) / 512 * 512; left > 0;)
                {
                    var count = (int)Math.Min(left, buffer.Length);
                    tar.ReadExactly(buffer, 0, count);
                    closed.Write(buffer, 0, count);
                    left -= count;
                }
            }
            foreach (var (path, text, link) in Ours) closed.Write(Entry(path, text, link));
            closed.Write(new byte[1024]);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { throw new HostProblem("The Linux file could not be read."); }
    }

    /// <summary>Octal digits, or a binary number for what is 8 GB or more.</summary>
    private static long Size(ReadOnlySpan<byte> head)
    {
        var field = head.Slice(124, 12);
        long size = 0;
        if ((field[0] & 0x80) != 0) foreach (var b in field[4..]) size = size << 8 | b;
        else foreach (var b in field) if (b is >= (byte)'0' and <= (byte)'7') size = size << 3 | (long)(b - '0');
        return size >= 0 ? size : throw new InvalidDataException("not a tar");
    }

    private static byte[] Entry(string path, string? text, string? link)
    {
        var body = Encoding.ASCII.GetBytes(text ?? "");
        var entry = new byte[512 + (body.Length + 511) / 512 * 512];
        void Put(int at, string value) => Encoding.ASCII.GetBytes(value, entry.AsSpan(at));
        Put(0, path);
        Put(100, link == null ? "0000644\0" : "0000777\0");
        Put(108, "0000000\0"); // root
        Put(116, "0000000\0");
        Put(124, Convert.ToString(body.Length, 8).PadLeft(11, '0') + "\0");
        Put(136, "00000000000\0");
        Put(148, "        ");
        Put(156, link == null ? "0" : "2");
        Put(157, link ?? "");
        Put(257, "ustar\0" + "00");
        Put(148, Convert.ToString(entry.Take(512).Sum(b => b), 8).PadLeft(6, '0') + "\0 ");
        body.CopyTo(entry, 512);
        return entry;
    }
}
