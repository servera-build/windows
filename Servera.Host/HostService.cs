using System.Text.Json;
using System.Text.RegularExpressions;
using Servera.Core.Host;

namespace Servera.Host;

/// <summary>
/// The helper's work (docs/this-pc.md): one Linux in WSL2, a distribution of its own with a whole Servera in it, held open while
/// the person wants it. Its data exists nowhere else, so nothing here deletes a distribution but <see cref="Remove"/>, asked for
/// by name, and what is left of one that never ran.
/// Steps run one at a time; the status can be read while one runs for minutes. <c>Host/HostService.swift</c> is the Mac's.
/// </summary>
public sealed partial class HostService
{
    private const string Busy = "Servera Host is busy with another step";
    private const string NoServer = "This PC is not a server";
    private const string Serving = "Serving";
    private const string Stopped = "Stopped: its services are down until it starts again";
    private const string WslHangs = "WSL does not answer any more. Restart Windows, and Servera starts again after you sign in.";
    private static readonly Version OldestWsl = new(2, 7, 3);
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(30);

    private readonly HostPlace place;
    private readonly IWsl wsl;
    private readonly IPc pc;
    private readonly ILinuxImage images;
    private readonly HostDev? dev;
    private readonly string version;

    private readonly Lock gate = new();
    private readonly SemaphoreSlim steps = new(1, 1), looks = new(1, 1);
    // Under `gate`.
    private HostStatus status;
    private bool wanted, busy, resume;
    private DateTimeOffset? moveSeen;
    private DateTimeOffset nextTry;
    private int startTries;
    // Of the step that runs.
    private IHeld? held;
    private int silent;

    public HostService(HostPlace place, IWsl wsl, IPc pc, ILinuxImage images, string version = "", HostDev? dev = null)
    {
        (this.place, this.wsl, this.pc, this.images, this.version, this.dev) = (place, wsl, pc, images, version, dev);
        Directory.CreateDirectory(place.Folder);
        var kept = Read(place.State, HostJson.Default.HostKept);
        (wanted, moveSeen) = (kept?.Wanted ?? false, kept?.MoveSeen);
        // The state may be lost, or of a version this one cannot read. The mark says that there is an installation all the same.
        (status, var byMark) = HostStatus.TakenUp(kept?.Status, ReadMark());
        if (byMark) wanted = true;
        status = status with { Moving = false, Version = version, Log = "", ReachesHome = status.ReachesHome ?? false };
        // A step that was cut off. Installing goes on by itself; starting and stopping are settled by KeepUp, from what Linux does.
        (HostPhase, string)? now = status.Phase switch
        {
            HostPhase.Creating or HostPhase.Starting or HostPhase.Installing when status is { Mode: HostMode.Installation, Installed: false } => (HostPhase.Installing, status.Detail),
            HostPhase.Starting or HostPhase.Stopping or HostPhase.Installing => (HostPhase.Stopped, status.Detail),
            HostPhase.Creating or HostPhase.Joining => (HostPhase.Failed, "Setting up was interrupted"),
            HostPhase.Removing => (HostPhase.Failed, "Removing was interrupted"),
            _ => null,
        };
        if (status.Phase == HostPhase.Removing) wanted = false;
        if (now is var (phase, detail)) status = status with { Phase = phase, Detail = detail };
        resume = status.Phase == HostPhase.Installing;
        // It was gone, and only the last word is missing.
        if (kept?.Status?.Phase == HostPhase.Removing && wsl.FolderOf(place.Name) == null) Forget();
    }

    // What the app asks

    public HostStatus Status
    {
        get { lock (gate) return status with { Unsettled = moveSeen != null }; }
    }

    public async Task<HostReply> Answer(HostRequest request)
    {
        static HostReply Said(string? error) => new() { Error = error };
        return request switch
        {
            { Call: HostCall.Status } => new() { Status = Status },
            { Call: HostCall.Install, Install: { } setup } => Said(Install(setup)),
            { Call: HostCall.SetupToken } => await SetupToken(),
            { Call: HostCall.RecoveryFile } => await RecoveryFile(),
            { Call: HostCall.RemoveInstallation } => Said(await UnlessRefused(new HostAsk.Remove(HostMode.Installation), () => Remove(HostMode.Installation))),
            { Call: HostCall.RemoveUnread } => Said(await UnlessRefused(new HostAsk.RemoveUnread(), () => Remove(HostMode.Installation, unread: true))),
            { Call: HostCall.Remove } => Said(await UnlessRefused(new HostAsk.Remove(HostMode.Node), () => Remove(HostMode.Node))),
            { Call: HostCall.Look } => Said(await LookNow()),
            { Call: HostCall.SetRunning, On: true } => Said(SetRunning(true)),
            { Call: HostCall.SetRunning, On: false } => Said(await UnlessRefused(new HostAsk.Stop(), () => SetRunning(false))),
            { Call: HostCall.SetKeepAwake, On: { } on } => Said(SetKeepAwake(on)),
            { Call: HostCall.Install or HostCall.SetRunning or HostCall.SetKeepAwake } => Said("The request could not be read"),
            _ => Said("This version of Servera Host cannot do that yet"),
        };
    }

    private string? Install(HostInstall setup)
    {
        if (setup.Size.DiskGB < 20) return "Servera needs a disk of 20 GB or more";
        lock (gate)
        {
            if (busy) return Busy;
            switch (status)
            {
                case { Phase: HostPhase.None }:
                case { Mode: HostMode.Installation, Phase: HostPhase.Failed, Installed: false } when !IsOurs: // nothing was made yet
                    status = Fresh() with { Mode = HostMode.Installation, NodeName = setup.NodeName, Size = setup.Size, KeepAwake = setup.KeepAwake };
                    break;
                case { Mode: HostMode.Installation, Phase: HostPhase.Failed, Installed: false }: break; // goes on where it stopped, in the Linux it made
                case { Mode: HostMode.Installation }: return "Servera is already on this PC";
                default: return $"This PC is already a server of {status.Elsewhere ?? "an installation"}";
            }
            status = status with { PanelPort = PanelPort, AppsPort = AppsPort };
            (wanted, resume) = (true, false);
            Begin(HostPhase.Installing, "Setting up");
        }
        Step(RunInstall);
        return null;
    }

    private string? SetRunning(bool on)
    {
        lock (gate)
        {
            if (busy) return Busy;
            if (!Made) return NoServer;
            (wanted, startTries) = (on, 0);
            Begin(on ? HostPhase.Starting : HostPhase.Stopping, on ? "Starting Linux" : "Stopping Linux");
        }
        Step(on ? Start : Stop);
        return null;
    }

    private string? SetKeepAwake(bool on)
    {
        lock (gate)
        {
            status = status with { KeepAwake = on };
            Save();
        }
        ApplyAwake();
        return null;
    }

    private async Task<string?> LookNow()
    {
        if (await Running() != true) return "Servera is not running on this PC";
        var look = await Settle();
        ApplyAwake();
        return look == null ? "Servera on this PC did not say where it is" : null;
    }

    /// <summary>These run beside the steps, which may take minutes. Nothing they read is logged, kept or put in the status.</summary>
    private async Task<HostReply> SetupToken()
    {
        var token = (await AskInstallation("sed -n 's/^SERVERA_SETUP_TOKEN=//p' /opt/servera/.env"))?.Trim() ?? "";
        return Token().IsMatch(token) ? new() { Token = token } : new() { Error = "Servera on this PC did not give its setup token" };
    }

    private async Task<HostReply> RecoveryFile()
    {
        var file = await AskInstallation("cat /opt/servera/.env");
        return file?.Contains("SERVERA_SECRET_KEY=", StringComparison.Ordinal) == true ? new() { File = file } : new() { Error = "Servera on this PC did not give its keys" };
    }

    private async Task<string?> AskInstallation(string command)
    {
        lock (gate) if (status is not { Mode: HostMode.Installation, Installed: true, Phase: HostPhase.Running }) return null;
        return await Inside(command, Short) is { Ok: true } answer ? answer.Text : null;
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Token();

    /// <summary>Asks the Linux, before something takes it away, whether that may be: the last look may be a minute old.</summary>
    private async Task<string?> UnlessRefused(HostAsk ask, Func<string?> go)
    {
        // It would be refused for that anyway, and may be free by the time it is asked for.
        lock (gate) if (busy) return Busy;
        if (!HostAsk.AsksFirst(IsOurs, await Running())) return go();
        var look = await Settle();
        bool moving, joined, unsettled;
        // It is not off, whatever the last step made of it.
        lock (gate) (moving, joined, unsettled) = (HostMove.Holds(moveSeen, HostPhase.Running, pc.Now), status.Joined, moveSeen != null);
        return ask.Refusal(look, moving, joined, unsettled) ?? go();
    }

    /// <summary>
    /// Deletes the distribution. The caller names what it believes is in it: Remove This PC on an installation elsewhere must
    /// never delete one that lives here.
    /// </summary>
    /// <param name="mode">What it is.</param>
    /// <param name="unread">The person knows that Linux does not say what became of a move.</param>
    private string? Remove(HostMode mode, bool unread = false)
    {
        bool before;
        lock (gate)
        {
            if (busy) return Busy;
            if (status.Phase == HostPhase.None) return NoServer;
            if (status.Mode != mode) return mode == HostMode.Node ? HostAsk.HoldsInstallation : "There is no Servera of its own on this PC";
            before = wanted;
            wanted = false;
            Begin(HostPhase.Removing, "Removing Linux");
        }
        Step(async () =>
        {
            if (mode == HostMode.Installation && !unread && await BecameOfMove() is { } why)
            {
                lock (gate) wanted = before;
                Set(await Running() == false ? HostPhase.Stopped : HostPhase.Running, why);
                return;
            }
            // Somebody else's of that name is not there for us.
            if (IsOurs)
            {
                // What the mark says counts whatever is known.
                if (mode == HostMode.Node && ReadMark() != null) throw new HostProblem(HostAsk.HoldsInstallation);
                await PowerOff();
                await Unregister();
            }
            Forget();
        });
        return null;
    }

    // Looking after it

    /// <summary>
    /// At sign-in, every minute, and at once when the PC woke up: a Linux that should run, runs, and one that should not, does not.
    /// </summary>
    public async Task KeepUp()
    {
        await steps.WaitAsync();
        try
        {
            if (Due() is not var (on, phase)) return;
            if (phase == HostPhase.Installing) { await Claimed(RunInstall); return; }
            var running = await Running();
            await ((on, running) switch
            {
                (true, true) when phase == HostPhase.Running => Look(),
                (true, null) when phase == HostPhase.Running => Silent(),
                // It failed before: only what answers by itself makes that good.
                (true, null) => await pc.Health(PanelPort) != null ? Claimed(() => { Serve(); return Task.CompletedTask; }) : Claimed(() => throw new HostProblem(WslHangs)),
                (true, _) => Claimed(Start),
                (false, true) => StopUnlessMoving(),
                _ when phase != HostPhase.Stopped => Claimed(() => { Set(HostPhase.Stopped, Stopped); return Task.CompletedTask; }),
                _ => Task.CompletedTask,
            });
        }
        finally
        {
            ApplyAwake();
            steps.Release();
        }
    }

    /// <summary>Whether there is anything to look after now.</summary>
    private (bool On, HostPhase Phase)? Due()
    {
        lock (gate)
        {
            if (busy) return null;
            if (resume) return (true, HostPhase.Installing);
            // One that did not start is tried again: everything it serves is down. A setup that failed waits for the person.
            var again = status.Phase == HostPhase.Failed && wanted && pc.Now >= nextTry;
            return Made && (status.Phase is HostPhase.Running or HostPhase.Stopped || again) ? (wanted, status.Phase) : null;
        }
    }

    /// <summary>A step of the helper's own, unless a person asked for one meanwhile: theirs goes first.</summary>
    private async Task Claimed(Func<Task> work)
    {
        lock (gate)
        {
            if (busy) return;
            (busy, resume) = (true, false);
        }
        await Try(work);
    }

    private async Task StopUnlessMoving()
    {
        await Settle();
        bool moving;
        lock (gate) moving = Moving;
        await Claimed(async () =>
        {
            if (moving) Set(HostPhase.Running, HostAsk.Moving); else await Stop();
        });
    }

    /// <summary>What a person asks for during a look waits its turn, and is not refused.</summary>
    private async Task Look()
    {
        Hold();
        if (await Settle() == null) { await Silent(); return; }
        silent = 0;
        // One that runs may still be starting its containers, or updating itself: that is said, and nothing else is done.
        var fine = Status.Mode != HostMode.Installation || await pc.Health(PanelPort) != null;
        Say(fine ? Serving : "Linux runs, but Servera does not answer");
    }

    /// <summary>
    /// WSL or the Linux does not answer. While the dashboard does, the server is fine and is left alone. Otherwise, at the third
    /// look, Linux is ended, which is like pulling the plug, and started again: never in the middle of a move.
    /// </summary>
    private async Task Silent()
    {
        if (await pc.Health(PanelPort) != null)
        {
            silent = 0;
            Say("Serving. How Linux is cannot be said: WSL does not answer.");
            return;
        }
        bool moving;
        lock (gate) moving = Moving;
        if (++silent < 3 || moving)
        {
            Say("Servera does not answer, and is looked at again in a minute");
            return;
        }
        silent = 0;
        await Claimed(async () =>
        {
            if (!(await wsl.Run(["--terminate", place.Name], TimeSpan.FromMinutes(1))).Ok) throw new HostProblem(WslHangs);
            await Start();
        });
    }

    /// <summary>How the one that runs is; nothing when a step has begun meanwhile.</summary>
    private void Say(string detail)
    {
        lock (gate) if (!busy && status.Phase == HostPhase.Running && status.Detail != detail) Set(HostPhase.Running, detail);
    }

    private void ApplyAwake()
    {
        bool on;
        lock (gate) on = HostMove.KeepsAwake(status, moveSeen, pc.Now);
        pc.KeepAwake(on);
    }

    // The home may move (ADR 0115)

    /// <summary>Whether a move is under way by the last look. Under <see cref="gate"/>.</summary>
    private bool Moving => HostMove.Holds(moveSeen, status.Phase, pc.Now);

    /// <summary>
    /// Looks into the Linux and becomes what it says: once Servera has moved, a server of the installation. The state is written
    /// first and the mark goes last, so whatever cuts this off, the next look ends it. The other way round for one that was made
    /// the home again. Null when it does not say.
    /// </summary>
    private async Task<LinuxLook?> Settle()
    {
        LinuxLook? look = null;
        // One look at a time: one that hangs is not asked again beside it.
        if (await looks.WaitAsync(Short))
        {
            try { if (await Inside(LinuxLook.Command(), Short) is { Ok: true } answer) look = LinuxLook.Read(answer.Text); }
            finally { looks.Release(); }
        }
        lock (gate)
        {
            if (look == null)
            {
                if (!Moving) status = status with { Moving = false };
                return null;
            }
            var known = moveSeen != null;
            moveSeen = look.Moving ? pc.Now : null;
            status = status with { Moving = look.Moving, IsCopy = look.Retired };
            if (status.Settled(look, File.Exists(place.Mark)) is not { } next)
            {
                if (known != look.Moving) Save();
                return look;
            }
            if (next.Mode == HostMode.Installation && !Write(place.Mark, HostMark.Of(next), HostJson.Default.HostMark)) return look;
            (status, startTries) = (next, 0);
            if (Save() && next.Mode == HostMode.Node) Delete(place.Mark);
        }
        return look;
    }

    /// <summary>
    /// One that was last seen in the middle of a move is asked whose it is, and started for that when it is off: it may be a server
    /// by now, and hold what is nowhere else. Why it is kept, or null.
    /// </summary>
    private async Task<string?> BecameOfMove()
    {
        lock (gate) if (moveSeen == null) return null;
        if (!IsOurs) return null;
        try { await StartLinux(); }
        catch (HostProblem) { return HostAsk.Unread; }
        var look = await Settle();
        lock (gate) return new HostAsk.Remove(HostMode.Installation).Refusal(look, look?.Moving == true, status.Joined, moveSeen != null);
    }

    // Installing

    /// <summary>
    /// Every step looks first whether it is done, so that a try after a failure, or after the helper was ended in the middle, goes
    /// on where the last one stopped.
    /// </summary>
    private async Task RunInstall()
    {
        Begin(HostStep.Wsl, "Looking at this PC");
        await CheckWsl();
        var folder = wsl.FolderOf(place.Name);
        if (folder != null && !place.Holds(folder)) throw new HostProblem(NotOurs);
        if (folder != null && ReadMark() == null) await ClearEarlier();
        if (!IsOurs) await Make();
        Delete(place.Making);

        Begin(HostStep.Start, "Starting Linux");
        await StartLinux();
        DropDownloads();
        var look = await Settle();
        if (Status.Mode == HostMode.Node) { Serve(); return; }

        Begin(HostStep.Install, "Installing Servera");
        if (!await Answers())
        {
            // An earlier try may have come as far as having them itself.
            if (look?.Role is LinuxRole.Empty) CheckPorts();
            var ran = await Inside(LinuxScripts.Install(NameOf(Status.NodeName), dev?.Installer ?? LinuxScripts.Get), TimeSpan.FromHours(1), Log);
            if (!ran.Ok) throw new HostProblem("Servera could not be installed");
        }
        await WaitUntilUp();
        await Settle();
        if (Status.Mode == HostMode.Installation)
        {
            lock (gate) (status, startTries) = (status with { Installed = true, Step = HostStep.Ready, StepBegan = null }, 0);
            Write(place.Mark, HostMark.Of(Status), HostJson.Default.HostMark);
        }
        Serve();
    }

    private async Task CheckWsl()
    {
        var ran = await wsl.Run(["--version"], Short);
        if (ran.Late) throw new HostProblem(WslHangs);
        // The first line has WSL's own version, after words in the person's language.
        var found = ran.Ok && Number().Match(ran.Text.Split('\n')[0]) is { Success: true } match ? Version.Parse(match.Value) : null;
        if (found == null) throw new HostProblem("Servera needs WSL. In a terminal opened as administrator, run: wsl --install --no-distribution. Then restart Windows.");
        if (found < OldestWsl) throw new HostProblem($"Servera needs WSL {OldestWsl} or newer, and this PC has {found}. In a terminal, run: wsl --update.");
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex Number();

    /// <summary>One without a mark. When it was cut off while it was made, it never ran. Otherwise it is asked, and kept unless it is empty.</summary>
    private async Task ClearEarlier()
    {
        if (!File.Exists(place.Making))
        {
            LinuxLook? look = null;
            try
            {
                await StartLinux();
                look = await Inside(LinuxLook.Command(), Short) is { Ok: true } answer ? LinuxLook.Read(answer.Text) : null;
            }
            catch (HostProblem) { }
            if (look?.Role is LinuxRole.Home) throw new HostProblem(HostAsk.HoldsInstallation + ".");
            if (look?.Role is not LinuxRole.Empty) throw new HostProblem($"An earlier Linux is on this PC and did not say that it is empty, so it was kept: {place.Linux}.");
            await PowerOff();
        }
        await Unregister();
    }

    private async Task Make()
    {
        CheckPorts();
        // The installer asks for 20 GB as well.
        if (pc.FreeBytes(place.Folder) / (1L << 30) is < 20 and var free) throw new HostProblem($"This PC has {free} GB of free disk space, and Servera needs 20.");
        Begin(HostStep.Download, "Downloading Linux");
        var image = dev?.Linux ?? await images.Get(place.Folder, done => { lock (gate) status = status with { Progress = done }; });

        Begin(HostStep.Start, "Making the Linux");
        var closed = Path.Combine(place.Folder, "linux-closed.tar.gz");
        await Task.Run(() => LinuxImage.Close(image, closed));
        await File.WriteAllTextAsync(place.Making, "");
        var ran = await wsl.Run(["--install", "--from-file", closed, "--name", place.Name, "--location", place.Linux, "--vhd-size", $"{Status.Size?.DiskGB ?? 100}GB", "--no-launch"], TimeSpan.FromMinutes(20), line: Log);
        if (!ran.Ok || !IsOurs)
        {
            if (IsOurs) await Unregister(); // nothing ever ran in it
            throw new HostProblem("Linux could not be made");
        }
        // From here on there is something to lose.
        if (!Write(place.Mark, HostMark.Of(Status), HostJson.Default.HostMark)) throw new HostProblem("The mark beside the Linux could not be written.");
    }

    /// <summary>The ports cannot be changed yet (servera#254), and whoever has one now would get what is meant for Servera.</summary>
    private void CheckPorts()
    {
        var taken = Ports.Select(port => (port, holder: pc.Holder(port))).Where(p => p.holder != null).GroupBy(p => p.holder).ToList();
        if (taken.Count == 0) return;
        static string Of(int[] ports) => ports.Length == 1 ? $"port {ports[0]}" : $"ports {string.Join(", ", ports[..^1])} and {ports[^1]}";
        throw new HostProblem($"Servera needs {string.Join(", and ", taken.Select(g => $"{Of([.. g.Select(p => p.port)])}, which {g.Key} uses"))}.");
    }

    private int PanelPort => dev?.PanelPort ?? 8080;
    private int AppsPort => dev?.AppsPort ?? 80;
    private int[] Ports => dev?.PanelPort == null ? [80, 443, 8080] : [AppsPort, PanelPort];

    /// <summary>A name the installer takes.</summary>
    public static string NameOf(string? name)
    {
        var clean = new string((name ?? "").ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray()).Trim('-');
        return clean.Length == 0 ? "pc" : clean[..Math.Min(clean.Length, 63)].TrimEnd('-');
    }

    // Starting and stopping

    private async Task Start()
    {
        Set(HostPhase.Starting, "Starting Linux");
        if (!IsOurs) throw new HostProblem("The Linux Servera was in is not on this PC any more.");
        // Another program may have taken a port while Linux was off.
        if (await Running() == false && Status.Mode == HostMode.Installation) CheckPorts();
        await StartLinux();
        await Settle();
        if (Status.Mode == HostMode.Installation) await WaitUntilUp();
        lock (gate) startTries = 0;
        Serve();
    }

    private void Serve()
    {
        silent = 0;
        // The wall is not there yet, and nothing may be published before it is.
        lock (gate) status = status with { HomeProblem = "Apps may still reach this PC and its network" };
        Set(HostPhase.Running, Serving);
    }

    private void Hold()
    {
        if (held is { Alive: true }) return;
        held?.Dispose();
        held = wsl.Hold(place.Name);
    }

    private async Task StartLinux()
    {
        Hold();
        var ran = await Inside(LinuxScripts.Started, TimeSpan.FromMinutes(6));
        if (!ran.Ok) throw new HostProblem("Linux did not start");
    }

    /// <summary>Our control plane answers inside, and this PC's port is that one's.</summary>
    private async Task<bool> Answers() =>
        await Inside(LinuxScripts.Health(PanelPort), Short) is { Ok: true } inside && inside.Text.Contains("version", StringComparison.Ordinal)
        && (await pc.Health(PanelPort))?.Trim() == inside.Text.Trim();

    private async Task WaitUntilUp()
    {
        var end = pc.Now + TimeSpan.FromMinutes(6);
        for (var turn = 1; pc.Now < end; turn++)
        {
            if (await Answers()) return;
            // It may end a move meanwhile that a restart had cut off, and be gone from here.
            if (turn % 10 == 0 && await Settle() != null && Status.Mode == HostMode.Node) return;
            await pc.Wait(TimeSpan.FromSeconds(2));
        }
        // A move past its last step goes on until the new home answers, and Linux must run for that.
        lock (gate) if (Moving) return;
        throw new HostProblem(await Inside(LinuxScripts.Health(PanelPort), Short) is { Ok: true } ? "Servera runs, but Windows does not reach it. Is localhostForwarding off in .wslconfig?" : "Servera did not answer");
    }

    private async Task Stop()
    {
        Set(HostPhase.Stopping, "Stopping Linux");
        await PowerOff();
        lock (gate) status = status with { Moving = false };
        Set(HostPhase.Stopped, Stopped);
    }

    /// <summary>From inside, so that databases close properly. Ending it from here is for one that does not do it.</summary>
    private async Task PowerOff()
    {
        if (await Running() != false)
        {
            await Inside(LinuxScripts.PowerOff, TimeSpan.FromMinutes(3));
            for (var turn = 0; turn < 60 && await Running() == true; turn++) await pc.Wait(TimeSpan.FromSeconds(2));
            if (await Running() != false && !(await wsl.Run(["--terminate", place.Name], TimeSpan.FromMinutes(1))).Ok) throw new HostProblem("Linux did not stop");
        }
        held?.Dispose();
        held = null;
    }

    /// <summary>Only ours, by Windows' own record; whether it may go is the caller's to know. <c>wsl --unregister</c> asks nothing.</summary>
    private async Task Unregister()
    {
        if (!IsOurs) throw new HostProblem(NotOurs);
        held?.Dispose();
        held = null;
        var ran = await wsl.Run(["--unregister", place.Name], TimeSpan.FromMinutes(5));
        if (wsl.FolderOf(place.Name) != null) throw new HostProblem(ran.Late ? WslHangs : "Linux could not be deleted");
        Delete(place.Mark);
    }

    /// <summary>Nothing of the server is left. What is not the helper's own stays.</summary>
    private void Forget()
    {
        Delete(place.Mark);
        Delete(place.Making);
        DropDownloads();
        DeleteEmpty(place.Linux);
        DeleteEmpty(place.Menu);
        lock (gate)
        {
            (moveSeen, status, startTries) = (null, Fresh(), 0);
            Save();
        }
    }

    private void DropDownloads()
    {
        foreach (var file in Directory.EnumerateFiles(place.Folder)) if (Downloaded().IsMatch(Path.GetFileName(file))) File.Delete(file);
    }

    [GeneratedRegex(@"^linux-(closed\.tar\.gz|[0-9a-f]{12}\.wsl(\.part)?)$")]
    private static partial Regex Downloaded();

    // WSL

    private string NotOurs => $"This PC has another Linux called {place.Name}, which Servera Host did not make. It was left alone.";

    private bool IsOurs => place.Holds(wsl.FolderOf(place.Name));

    /// <summary>Null when WSL does not say.</summary>
    private async Task<bool?> Running()
    {
        var ran = await wsl.Run(["--list", "--running", "--quiet"], Short);
        // It also fails when nothing runs, in the person's language. An error of its own names where it is from.
        if (ran.Late || ran.Text.Contains("Wsl/", StringComparison.Ordinal) || ran.Last.Contains("Wsl/", StringComparison.Ordinal)) return null;
        return ran.Ok && ran.Text.Split('\n').Any(l => l.Trim().Equals(place.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Runs a script as root. It is all read before it begins, so that nothing in it takes the rest of it for its own input. With
    /// <c>--exec</c>: after <c>--</c>, a shell of WSL's would fill in every <c>$</c> first.
    /// </summary>
    private Task<Ran> Inside(string script, TimeSpan limit, Action<string>? line = null) =>
        wsl.Run(["-d", place.Name, "-u", "root", "--cd", "/", "--exec", "bash", "-c", "eval \"$(cat)\""], limit, script.ReplaceLineEndings("\n") + "\n", line);

    // The state

    /// <summary>Not a server.</summary>
    private HostStatus Fresh() => new() { Version = version, ReachesHome = false };

    /// <summary>Whether there is a server here to start and stop. Under <see cref="gate"/>.</summary>
    private bool Made => status.Phase != HostPhase.None && (status.Mode == HostMode.Installation ? status.Installed : status.Joined);

    /// <summary>A step begins before the call that asks for it returns. Under <see cref="gate"/>.</summary>
    private void Begin(HostPhase phase, string detail)
    {
        busy = true;
        status = status with { Phase = phase, Detail = detail, Log = "" };
        Save();
    }

    private void Begin(HostStep step, string detail)
    {
        lock (gate) status = status with { Step = step, StepBegan = pc.Now, Progress = null };
        Set(HostPhase.Installing, detail);
    }

    private void Set(HostPhase phase, string detail)
    {
        lock (gate)
        {
            status = status with { Phase = phase, Detail = detail, Log = phase == HostPhase.Failed ? status.Log : "" };
            Save();
        }
    }

    /// <summary>The step that was asked for last. It ends a moment after the status says so: only then may the next one be asked for.</summary>
    public Task Stepping { get; private set; } = Task.CompletedTask;

    private void Step(Func<Task> work) => Stepping = Task.Run(async () =>
    {
        await steps.WaitAsync();
        try { await Try(work); }
        finally
        {
            ApplyAwake();
            steps.Release();
        }
    });

    private async Task Try(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e)
        {
            // A sentence says it all; a word or two are followed by what the step printed last.
            var what = e is HostProblem or IOException or UnauthorizedAccessException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            lock (gate)
            {
                if (!what.EndsWith('.') && status.Log.Split('\n')[^1] is { Length: > 0 } last) what += ": " + last;
                nextTry = pc.Now + TimeSpan.FromMinutes(Math.Min(15, Math.Pow(2, startTries++)));
            }
            Set(HostPhase.Failed, what);
        }
        finally { lock (gate) busy = false; }
    }

    /// <summary>The last lines a step printed.</summary>
    private void Log(string raw)
    {
        var line = Colours().Replace(raw, "").Trim();
        if (line.Length == 0) return;
        lock (gate) status = status with { Log = string.Join('\n', status.Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Append(line[..Math.Min(line.Length, 300)]).TakeLast(30)) };
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Colours();

    /// <summary>Under <see cref="gate"/>.</summary>
    private bool Save() => Write(place.State, new() { Status = status with { Log = "" }, Wanted = wanted, MoveSeen = moveSeen }, HostJson.Default.HostKept);

    /// <summary>A mark that cannot be read is a mark all the same.</summary>
    private HostMark? ReadMark() => File.Exists(place.Mark) ? Read(place.Mark, HostJson.Default.HostMark) ?? new() { Installed = true } : null;

    /// <summary>Also where its folder is gone.</summary>
    private static void Delete(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private static void DeleteEmpty(string? folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        try { return JsonSerializer.Deserialize(File.ReadAllBytes(path), type); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The old one or the new one, never half of it, also when the power goes.</summary>
    private static bool Write<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try
        {
            using (var file = File.Create(path + ".new"))
            {
                JsonSerializer.Serialize(file, value, type);
                file.Flush(flushToDisk: true);
            }
            File.Move(path + ".new", path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>For trying the helper beside a Servera that is there (docs/this-pc.md). Only a debug build reads it.</summary>
/// <param name="Linux">A .wsl file in the place of Ubuntu's.</param>
/// <param name="Installer">A command in the place of Servera's installer.</param>
public sealed record HostDev(string? Linux = null, string? Installer = null, int? PanelPort = null, int? AppsPort = null);
