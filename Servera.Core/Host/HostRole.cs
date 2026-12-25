namespace Servera.Core.Host;

// Servera itself may move from this PC to another server (ADR 0115). The Linux here is then a server of the installation it
// once held. Here is what the helper and the app make of that; asking the Linux and writing the files is the helper's part.
// HostShared/HostRole.swift is the same for the Mac.

/// <summary>What the Linux on this PC is.</summary>
public abstract record LinuxRole
{
    private LinuxRole() { }

    /// <summary>Servera is not in it yet.</summary>
    public sealed record Empty : LinuxRole;
    /// <summary>It holds the installation.</summary>
    public sealed record Home : LinuxRole;
    /// <summary>It is a server of an installation whose home is elsewhere.</summary>
    /// <param name="Dials">Where its agent dials.</param>
    /// <param name="NodeId">This PC's server on the installation's list.</param>
    /// <param name="InstallationUrl">The installation's address.</param>
    public sealed record Worker(string Dials, Guid? NodeId = null, string? InstallationUrl = null) : LinuxRole;
}

/// <summary>
/// What the Linux says of itself (<c>VMLook</c> on the Mac). Its own .env is the only truth about whether it holds the
/// installation or is a server of one: the helper's state and mark follow it.
/// </summary>
/// <param name="Role">What it is.</param>
/// <param name="Moving">Servera is on its way from here to another server.</param>
/// <param name="Retired">
/// It holds an old copy: the installation runs elsewhere, and what asks for it here is passed on. A PC brought back from a
/// backup made before the move finds itself like that, with the .env of then.
/// </param>
public sealed record LinuxLook(LinuxRole Role, bool Moving = false, bool Retired = false)
{
    /// <summary>
    /// Run as root inside: says what <see cref="Read"/> reads. The last word says that the answer is whole. A move that left
    /// its file behind without its program ends to count after a quarter of an hour. Hand it to <c>sh</c> on its standard
    /// input, or with <c>wsl.exe --exec</c>. After <c>wsl.exe --</c> a shell fills in every <c>$</c> before it gets there, and an
    /// installation would look like an empty Linux: then the last word is missing.
    /// </summary>
    /// <param name="root">There for the tests.</param>
    public static string Command(string root = "") => $$"""
        env='{{root}}/opt/servera/.env' move='{{root}}/var/lib/servera/home/mover.json'
        retired='{{root}}/var/lib/docker/volumes/servera_servera-server-data/_data/retired.json'
        if [ -e "$env" ]; then
          echo there
          sed -n -E '/^(SERVERA_SERVER_URL|SERVERA_NODE_ID|SERVERA_INSTALLATION_URL)=/p' "$env" || exit 1
          echo
        fi
        if [ -e "$move" ]; then
          if [ -z "$(find "$move" -mmin -15)" ] && found=$(timeout 10 docker ps -aq --filter 'name=^/?servera-mover$' 2>/dev/null </dev/null) && [ -z "$found" ]; then :; else echo moving; fi
        fi
        if [ -e "$retired" ]; then echo retired; fi
        if [ -n "$env" ]; then echo whole; fi

        """.ReplaceLineEndings("\n");

    /// <summary>Null when the answer did not come whole.</summary>
    public static LinuxLook? Read(string answer)
    {
        var lines = answer.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || lines[^1] != "whole") return null;
        var moving = lines.Contains("moving");
        if (!lines.Contains("there")) return new(new LinuxRole.Empty(), moving);

        // As Docker reads the file: the last of a name counts.
        string? Value(string name) =>
            lines.LastOrDefault(l => l.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..].Trim(' ', '"', '\'') is { Length: > 0 } value ? value : null;

        // A server keeps the copy it was moved from, and that says nothing about it.
        if (Value("SERVERA_SERVER_URL") is not { } dials) return new(new LinuxRole.Home(), moving, lines.Contains("retired"));
        return new(new LinuxRole.Worker(dials, Guid.TryParseExact(Value("SERVERA_NODE_ID"), "D", out var id) ? id : null, Value("SERVERA_INSTALLATION_URL")), moving);
    }
}

/// <summary>
/// Kept beside the distribution's disk while it holds an installation, and gone with it: what the Linux is, whatever happens
/// to the helper's state.
/// </summary>
public sealed record HostMark
{
    public string? NodeName { get; init; }
    public HostSize? Size { get; init; }
    public int? PanelPort { get; init; }
    public int? AppsPort { get; init; }
    public bool Installed { get; init; }

    public static HostMark Of(HostStatus status) =>
        new() { NodeName = status.NodeName, Size = status.Size, PanelPort = status.PanelPort, AppsPort = status.AppsPort, Installed = status.Installed };
}

public sealed partial record HostStatus
{
    /// <summary>
    /// The installation that was made on this PC has moved, and the Linux, a server of it now, passes on what still asks for
    /// it at this PC's port. Only such a server has one.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool PassesOn => Mode == HostMode.Node && Joined && PanelPort != null && Phase is not (HostPhase.None or HostPhase.Removing);

    /// <summary>
    /// Where a helper that starts takes up: at its state, unless the mark says that there is an installation the state does
    /// not know of. Between the two a move may have been cut off after its state was written; then the state is the newer one,
    /// and the mark goes with the next look at the Linux.
    /// </summary>
    public static (HostStatus Status, bool ByMark) TakenUp(HostStatus? saved, HostMark? mark)
    {
        saved ??= new();
        if (mark == null || saved.Mode == HostMode.Installation || saved.PassesOn) return (saved, false);
        return (new()
        {
            Mode = HostMode.Installation,
            Phase = mark.Installed ? HostPhase.Stopped : HostPhase.Installing,
            NodeName = mark.NodeName,
            Size = mark.Size,
            PanelPort = mark.PanelPort,
            AppsPort = mark.AppsPort,
            Installed = mark.Installed,
        }, true);
    }

    /// <summary>
    /// What this PC is by what its Linux says, or null when that is what it is already. The size, the ports and what the
    /// person chose stay.
    /// </summary>
    /// <param name="look">What the Linux says.</param>
    /// <param name="marked">The mark of an installation is still there.</param>
    public HostStatus? Settled(LinuxLook look, bool marked) => look.Role switch
    {
        LinuxRole.Worker worker when Mode == HostMode.Installation || marked || NodeId == null && worker.NodeId != null => this with
        {
            Mode = HostMode.Node,
            Joined = true,
            Installed = false,
            NodeId = worker.NodeId ?? NodeId,
            InstallationUrl = worker.InstallationUrl ?? InstallationUrl,
            Step = null,
            StepBegan = null,
            Progress = null,
        },
        // Someone made the copy that stayed here the home again (servera-server home take).
        LinuxRole.Home when PassesOn => this with { Mode = HostMode.Installation, Joined = false, Installed = true, NodeId = null, InstallationUrl = null },
        _ => null,
    };
}

/// <summary>What a person may ask that would take the Linux away.</summary>
public abstract record HostAsk
{
    private HostAsk() { }

    public sealed record Stop : HostAsk;
    public sealed record Resize : HostAsk;
    /// <param name="Held">What the caller believes is in it.</param>
    public sealed record Remove(HostMode Held) : HostAsk;
    /// <summary>Remove an installation all the same, after <see cref="Unread"/> was the answer and the person was told.</summary>
    public sealed record RemoveUnread : HostAsk;

    public const string Moving = "Servera is moving to another server. This PC has to stay on until it is there.";
    public const string Elsewhere = "Servera is on another server now, and this PC is one of its servers. Remove it from the list of servers.";
    public const string Unread = "Servera was moving to another server when this PC was last asked, and it does not say what became of that.";
    public const string HoldsInstallation = "This PC has a Servera of its own, with its projects and data";

    /// <summary>
    /// Whether the Linux is asked first. Only one that is off, or not there, has nothing to say, and asking it would start it.
    /// </summary>
    /// <param name="there">Whether there is a distribution of ours.</param>
    /// <param name="running">By WSL's list; null when wsl.exe did not answer in time, which says nothing about the Linux.</param>
    public static bool AsksFirst(bool there, bool? running) => there && running != false;

    /// <summary>Why it cannot be, or null.</summary>
    /// <param name="look">Null when the Linux could not be asked: one that is broken can still be stopped and removed.</param>
    /// <param name="moving">A move is under way, by this look or by the last one (<see cref="HostMove.Holds"/>).</param>
    /// <param name="joined">A server whose setup broke off has nothing to lose.</param>
    /// <param name="unsettled">
    /// A move was seen in it, and no look since has said how that ended. It may be a server by now, with what is nowhere else.
    /// </param>
    public string? Refusal(LinuxLook? look, bool moving, bool joined, bool unsettled = false) => (this, look?.Role) switch
    {
        _ when moving || look is { Moving: true } => Moving,
        (Remove { Held: HostMode.Installation } or RemoveUnread, LinuxRole.Worker) => Elsewhere,
        (Remove { Held: HostMode.Installation }, null) when unsettled => Unread,
        (Remove { Held: HostMode.Node }, LinuxRole.Home) when joined => HoldsInstallation,
        _ => null,
    };
}

/// <summary>A move as the helper saw it last.</summary>
public static class HostMove
{
    /// <summary>
    /// Whether it still counts: a Linux that is off moves nothing, and one that does not answer any more must not hold the PC
    /// for ever.
    /// </summary>
    public static bool Holds(DateTimeOffset? seen, HostPhase phase, DateTimeOffset now) =>
        phase is not (HostPhase.None or HostPhase.Stopped or HostPhase.Removing) && now - seen < TimeSpan.FromMinutes(10);

    /// <summary>
    /// Whether the PC is kept from sleeping by itself: while it serves and the person wants it, and through a move whatever they
    /// want. Asleep between the last copy and the first answer, nobody would have Servera.
    /// </summary>
    public static bool KeepsAwake(HostStatus status, DateTimeOffset? seen, DateTimeOffset now) =>
        status is { Phase: HostPhase.Running, KeepAwake: true } || Holds(seen, status.Phase, now);
}
