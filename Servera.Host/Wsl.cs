using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace Servera.Host;

/// <summary>What a program said and how it ended.</summary>
/// <param name="Code">Null when it did not end in time.</param>
/// <param name="Text">What it answered; its warnings are not in it.</param>
/// <param name="Last">The last line it wrote, warnings too.</param>
public sealed record Ran(int? Code, string Text, string Last = "")
{
    public bool Ok => Code == 0;
    public bool Late => Code == null;
}

/// <summary>WSL as the helper needs it. The tests put one of their own here.</summary>
public interface IWsl
{
    /// <summary>Runs wsl.exe, which can hang like anything else: it is ended after <paramref name="limit"/>.</summary>
    /// <param name="input">Goes to its standard input.</param>
    /// <param name="line">Gets every line as it comes.</param>
    Task<Ran> Run(IReadOnlyList<string> args, TimeSpan limit, string? input = null, Action<string>? line = null);

    /// <summary>Keeps a distribution up: WSL ends one about 15 seconds after the last Windows program lets go of it.</summary>
    IHeld Hold(string distribution);

    /// <summary>The folder a distribution's disk is in, by Windows' own record; null when there is none of that name.</summary>
    string? FolderOf(string distribution);
}

public interface IHeld : IDisposable
{
    bool Alive { get; }
}

public sealed class Wsl : IWsl
{
    private static ProcessStartInfo Start(IReadOnlyList<string> args)
    {
        // Inbox or from the Store, wsl.exe is here. Without a full path, one beside the helper would be taken first.
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe"), args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.SystemDirectory,
        };
        start.Environment["WSL_UTF8"] = "1"; // or its own words come as UTF-16
        return start;
    }

    public async Task<Ran> Run(IReadOnlyList<string> args, TimeSpan limit, string? input = null, Action<string>? line = null)
    {
        using var process = new Process { StartInfo = Start(args) };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception e) { return new(-1, "", e.Message); }

        var text = new StringBuilder();
        var last = "";
        async Task Read(StreamReader from, bool answer)
        {
            while (await from.ReadLineAsync() is { } next)
            {
                lock (text)
                {
                    if (answer) text.Append(next).Append('\n');
                    if (!string.IsNullOrWhiteSpace(next)) last = next.Trim();
                }
                line?.Invoke(next);
            }
        }
        async Task Write()
        {
            try
            {
                if (input != null) await process.StandardInput.WriteAsync(input);
                process.StandardInput.Close();
            }
            catch (IOException) { } // it ended without reading it
        }

        var all = Task.WhenAll(Write(), Read(process.StandardOutput, answer: true), Read(process.StandardError, answer: false), process.WaitForExitAsync());
        var late = await Task.WhenAny(all, Task.Delay(limit)) != all;
        if (late)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
            _ = all.ContinueWith(t => t.Exception, TaskScheduler.Default); // seen, and no matter
        }
        else
        {
            try { await all; }
            catch (IOException e) { return new(-1, "", e.Message); }
        }
        lock (text) return new(late ? null : process.ExitCode, text.ToString(), last);
    }

    public IHeld Hold(string distribution)
    {
        // It outlives a helper that is ended, and goes when the distribution does.
        var process = Process.Start(Start(["-d", distribution, "--exec", "sleep", "infinity"]))!;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new Held(process);
    }

    private sealed class Held(Process process) : IHeld
    {
        public bool Alive => !process.HasExited;

        public void Dispose()
        {
            try { process.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            process.Dispose();
        }
    }

    public string? FolderOf(string distribution)
    {
        using var all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
        foreach (var id in all?.GetSubKeyNames() ?? [])
        {
            using var one = all!.OpenSubKey(id);
            if (one?.GetValue("DistributionName") is string name && name.Equals(distribution, StringComparison.OrdinalIgnoreCase))
                return one.GetValue("BasePath") as string ?? "";
        }
        return null;
    }
}
