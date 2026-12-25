using Servera.Core.Host;

namespace Servera.Host.Tests;

/// <summary>WSL as a test needs it: it notes what was asked of it, and has one Linux that does what the scripts say.</summary>
internal sealed class FakeWsl(HostPlace place) : IWsl
{
    public readonly List<string> Asked = [];
    public string? Folder;
    public bool Up, Hangs, LinuxHangs, FailsToMake;
    public string Version = "WSL version: 2.7.3.0\nKernel version: 6.6.114.1-1\n";
    public bool HasServera, HasEnv, Moving, Installs = true;
    /// <summary>Where its agent dials, once Servera has moved away.</summary>
    public string? Dials;
    public int Holds, Installed;
    public Action<string>? Before;

    private static Ran Good(string text = "") => new(0, text);
    public int Count(string what) { lock (Asked) return Asked.Count(a => a.StartsWith(what, StringComparison.Ordinal)); }

    public Task<Ran> Run(IReadOnlyList<string> args, TimeSpan limit, string? input = null, Action<string>? line = null)
    {
        var what = args[0] == "-d" ? "inside " + Name(input!) : string.Join(' ', args);
        lock (Asked) Asked.Add(what);
        Before?.Invoke(what);
        return Task.FromResult(Hangs ? new(null, "") : args[0] switch
        {
            "--version" => Version == "" ? new(1, "", "not installed") : Good(Version),
            "--list" => Up ? Good("docker-desktop\n" + place.Name + "\n") : new(-1, "There are no running distributions.\n"),
            "--install" => Make(),
            "--terminate" => Down(),
            "--unregister" => Unregister(),
            "-d" => Inside(Name(input!), input!, line),
            _ => throw new InvalidOperationException(what),
        });
    }

    private static string Name(string script) =>
        script.Contains("is-system-running", StringComparison.Ordinal) ? "started" : script.Contains("systemctl poweroff", StringComparison.Ordinal) ? "power off"
        : script.Contains("servera-setup", StringComparison.Ordinal) ? "install" : script.Contains("/healthz", StringComparison.Ordinal) ? "health"
        : script.Contains("mover.json", StringComparison.Ordinal) ? "look" : script.Contains("SETUP_TOKEN", StringComparison.Ordinal) ? "token" : script.StartsWith("cat ", StringComparison.Ordinal) ? "file" : throw new InvalidOperationException(script);

    private Ran Make()
    {
        if (FailsToMake) return new(1, "", "Not enough space");
        Folder = place.Linux;
        Directory.CreateDirectory(Folder);
        return Good();
    }

    private Ran Down()
    {
        Up = LinuxHangs = false;
        return Good();
    }

    private Ran Unregister()
    {
        Folder = null;
        return Down();
    }

    private Ran Inside(string script, string input, Action<string>? line)
    {
        if (Folder == null) return new(-1, "There is no distribution with the supplied name.\n");
        Up = true; // asking one that is off starts it
        if (LinuxHangs) return new(null, "");
        switch (script)
        {
            case "started": return Good();
            case "power off": return Down();
            case "install":
                Installed++;
                Assert.Contains("--private --no-firewall --node-name my-pc --yes", input, StringComparison.Ordinal);
                line?.Invoke("\u001b[1mPulling Servera\u001b[0m");
                if (!Installs) return new(1, "");
                return Good(HasServera = HasEnv = true);
            case "health": return HasServera ? Good("{\"version\":\"1\"}\n") : new(1, "");
            case "look": return Good((HasEnv ? "there\n" + (Dials == null ? "" : $"SERVERA_SERVER_URL={Dials}\nSERVERA_INSTALLATION_URL=https://k7f3q.servera.run\nSERVERA_NODE_ID={Guid.Empty}\n") : "") + (Moving ? "moving\n" : "") + "whole\n");
            case "token": return Good("0123456789abcdef0123456789abcdef\n");
            default: return Good("SERVERA_SECRET_KEY=secret\n");
        }
    }

    private static Ran Good(bool _) => Good();

    public IHeld Hold(string distribution)
    {
        Holds++;
        Up = Folder != null;
        return new Held(this);
    }

    private sealed class Held(FakeWsl wsl) : IHeld
    {
        private bool gone;
        public bool Alive => !gone && wsl.Up;
        public void Dispose() => gone = true;
    }

    public string? FolderOf(string distribution) => Folder;
}

internal sealed class FakePc(FakeWsl wsl) : IPc
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);
    public readonly Dictionary<int, string> Taken = [];
    public long Free = 100L << 30;
    public bool Awake, NoForwarding;
    /// <summary>What the dashboard answers although WSL does not.</summary>
    public string? Serves;

    public Task Wait(TimeSpan time) { Now += time; return Task.CompletedTask; }
    public string? Holder(int port) => Taken.GetValueOrDefault(port);
    public Task<string?> Health(int port) => Task.FromResult(Serves ?? (wsl is { Up: true, HasServera: true, Hangs: false, LinuxHangs: false } && !NoForwarding ? "{\"version\":\"1\"}" : null));
    public long FreeBytes(string folder) => Free;
    public void KeepAwake(bool on) => Awake = on;
}

internal sealed class FakeImage(string file) : ILinuxImage
{
    public int Asked;
    public Task<string> Get(string folder, Action<double> progress)
    {
        Asked++;
        progress(1);
        return Task.FromResult(file);
    }
}
