using System.Text.Json;
using System.Text.Json.Serialization;

namespace Servera.Core.Host;

// What the app and the helper that keeps Servera on this PC say to each other: JSON over a named pipe (docs/this-pc.md).
// HostShared/HostProtocol.swift is the same for the Mac.
//
// A field that begins with a value of its own has "set": the generated reader makes an "init" one that is missing false or null.

/// <summary>What the app may ask of the helper.</summary>
public enum HostCall
{
    /// <summary>The current <see cref="HostStatus"/>.</summary>
    Status,
    /// <summary>Makes this PC a server of an installation elsewhere (<see cref="HostRequest.SetUp"/>). Answered at once; how it goes on is in the status.</summary>
    SetUp,
    /// <summary>Installs a whole Servera on this PC (<see cref="HostRequest.Install"/>), or goes on where a failed try stopped. Answered like <see cref="SetUp"/>.</summary>
    Install,
    /// <summary>The token the owner's account is made with (<see cref="HostReply.Token"/>). It is in no status, log or file of the helper.</summary>
    SetupToken,
    /// <summary>The installation's .env, for the app's copy of the keys (<see cref="HostReply.File"/>): without them its backups cannot be read.</summary>
    RecoveryFile,
    /// <summary>Deletes the Linux with the whole installation in it. <see cref="Remove"/> refuses to.</summary>
    RemoveInstallation,
    /// <summary>
    /// The same for one that was in the middle of a move and does not say what became of it, which
    /// <see cref="RemoveInstallation"/> refuses with <see cref="HostAsk.Unread"/>. Only after the person was told.
    /// </summary>
    RemoveUnread,
    /// <summary>Looks at once, not within the minute, whether the installation is still here or on its way to another server (ADR 0115).</summary>
    Look,
    /// <summary>Starts or stops Servera (<see cref="HostRequest.On"/>).</summary>
    SetRunning,
    /// <summary>Changes what it may use of the PC (<see cref="HostRequest.Size"/>).</summary>
    Resize,
    /// <summary>Whether the PC is kept from sleeping by itself while it serves (<see cref="HostRequest.On"/>).</summary>
    SetKeepAwake,
    /// <summary>Whether apps may reach this PC's own programs and its network (<see cref="HostRequest.On"/>). Answered when it holds.</summary>
    SetReachesHome,
    /// <summary>Deletes the Linux of a server and forgets the setup. The app takes the server off the installation's list.</summary>
    Remove,
}

public sealed record HostRequest
{
    /// <summary>Null when a newer app asks for something this helper does not know.</summary>
    [JsonConverter(typeof(NameOrNull<HostCall>))]
    public HostCall? Call { get; init; }
    public HostSetup? SetUp { get; init; }
    public HostInstall? Install { get; init; }
    public HostSize? Size { get; init; }
    public bool? On { get; init; }
}

public sealed record HostReply
{
    /// <summary>Why it was not done, in a sentence for the person; null when it was, or has begun.</summary>
    public string? Error { get; init; }
    public HostStatus? Status { get; init; }
    public string? Token { get; init; }
    public string? File { get; init; }

    /// <summary>Without the token and the keys: this may end up in a log.</summary>
    public override string ToString() => $"HostReply {{ Error = {Error}, Status = {Status?.Phase} }}";
}

/// <summary>What Servera may use of the PC. The disk is taken as it fills, and only grows.</summary>
public sealed record HostSize(int Cpus, int MemoryGB, int DiskGB)
{
    /// <summary>
    /// Why a Linux of the size <paramref name="now"/> cannot get this one, or null. <paramref name="cores"/> and
    /// <paramref name="memory"/> are what WSL has, which is less than the PC: half of its memory, unless the person's
    /// .wslconfig says otherwise. That may also have become less than Servera was given, which is no reason to refuse the rest.
    /// </summary>
    public string? Refusal(HostSize now, int cores, int memory)
    {
        if (Cpus < 1 || Cpus > cores && Cpus > now.Cpus) return $"WSL has {cores} processors on this PC";
        if (MemoryGB < 2 || MemoryGB >= memory && MemoryGB > now.MemoryGB) return $"WSL has {memory} GB of memory on this PC";
        if (DiskGB < now.DiskGB) return "The disk cannot be made smaller";
        return null;
    }
}

/// <summary>What the app asks for when the person makes this PC a server of an installation elsewhere.</summary>
public sealed record HostSetup
{
    public required string InstallationUrl { get; init; }
    public required Guid NodeId { get; init; }
    public required string NodeName { get; init; }
    /// <summary>The installation's command for a server behind a router. It holds a token that can be used once.</summary>
    public required string JoinCommand { get; init; }
    public required HostSize Size { get; init; }
    public bool KeepAwake { get; set; } = true;

    /// <summary>Without the command: this may end up in a log.</summary>
    public override string ToString() => $"HostSetup {{ InstallationUrl = {InstallationUrl}, NodeName = {NodeName}, Size = {Size} }}";
}

/// <summary>What the app asks for when the person clicks Use This PC on the first screen (ADR 0099).</summary>
public sealed record HostInstall
{
    public required string NodeName { get; init; }
    public required HostSize Size { get; init; }
    public bool KeepAwake { get; set; } = true;
}

[JsonConverter(typeof(ModeName))]
public enum HostMode
{
    /// <summary>A server of an installation elsewhere (ADR 0088), also of one that was made here and has moved (<see cref="HostStatus.PassesOn"/>).</summary>
    Node,
    /// <summary>A whole installation (ADR 0099): its control plane and data are in the Linux on this PC.</summary>
    Installation,
}

/// <summary>How far installing has come; each is done before the next begins.</summary>
public enum HostStep { Wsl, Download, Start, Install, Ready }

[JsonConverter(typeof(PhaseName))]
public enum HostPhase
{
    /// <summary>Not a server.</summary>
    None,
    /// <summary>Making the distribution; the first time, downloading Linux.</summary>
    Creating,
    Starting,
    /// <summary>Running the installation's join command inside.</summary>
    Joining,
    /// <summary>Installing a whole Servera inside.</summary>
    Installing,
    Running,
    Stopping,
    Stopped,
    Removing,
    /// <summary>The last step failed; <see cref="HostStatus.Detail"/> says why, and setting up again goes on from there.</summary>
    Failed,
}

/// <summary>
/// What the helper says of itself, and what it keeps. Every field may be missing: while the app updates, it and the
/// helper are of different versions, and the helper reads what an older one kept.
/// </summary>
public sealed partial record HostStatus
{
    /// <summary>One this version does not know reads as <see cref="HostPhase.Failed"/>, never as none: making a server begins with clearing away what is left of an earlier one.</summary>
    public HostPhase Phase { get; init; }
    /// <summary>One line on what is happening or what went wrong.</summary>
    public string Detail { get; set; } = "";
    /// <summary>The last lines of what the current step printed.</summary>
    public string Log { get; set; } = "";
    /// <summary>The setup, once made. Without the join command, which holds a token.</summary>
    public string? InstallationUrl { get; init; }
    public Guid? NodeId { get; init; }
    public string? NodeName { get; init; }
    public HostSize? Size { get; init; }
    public bool KeepAwake { get; set; } = true;
    /// <summary>Whether it has joined the installation: a failure after that is one of starting, not of setting up.</summary>
    public bool Joined { get; init; }
    /// <summary>Why the last change of its size was not made; it runs as before.</summary>
    public string? SizeProblem { get; init; }
    /// <summary>The person lets apps reach this PC's own programs and its network (ADR 0114). Null: not said.</summary>
    public bool? ReachesHome { get; init; }
    /// <summary>Why they still can, though they should not.</summary>
    public string? HomeProblem { get; init; }
    public HostMode Mode { get; init; }
    /// <summary>
    /// Servera is on its way from this PC to another server: until it is there, the Linux is not stopped, changed or
    /// removed, and the PC does not sleep by itself (ADR 0115).
    /// </summary>
    public bool Moving { get; init; }
    /// <summary>A move was seen, and nothing has said since how it ended.</summary>
    public bool Unsettled { get; init; }
    /// <summary>What is in it is an old copy of an installation that runs elsewhere (<see cref="LinuxLook.Retired"/>).</summary>
    public bool IsCopy { get; init; }
    /// <summary>A whole installation: the step under way or failed, when it began, and how much of Linux is downloaded (0 to 1, when known).</summary>
    [JsonConverter(typeof(NameOrNull<HostStep>))]
    public HostStep? Step { get; init; }
    public DateTimeOffset? StepBegan { get; init; }
    public double? Progress { get; init; }
    /// <summary>Whether the installation was made: a failure after that is one of starting, not of installing.</summary>
    public bool Installed { get; init; }
    /// <summary>The ports of this PC the dashboard and the apps are at: 8080 and 80 today (servera#254). The app reads them here, always.</summary>
    public int? PanelPort { get; init; }
    public int? AppsPort { get; init; }
    /// <summary>The helper's own version, so that the app can tell an old one.</summary>
    public string Version { get; set; } = "";

    /// <summary>
    /// The installation elsewhere this PC is a server of, as people name it; null when it is of none. Also one that has
    /// taken this PC off its list meanwhile, which the helper is not told.
    /// </summary>
    [JsonIgnore]
    public string? Elsewhere =>
        Mode != HostMode.Node || Phase is HostPhase.None or HostPhase.Removing ? null
        : Uri.TryCreate(InstallationUrl, UriKind.Absolute, out var url) && url.Host.Length > 0 ? url.Host : "another Servera";
}

/// <summary>What the helper keeps on the disk between two runs.</summary>
public sealed record HostKept
{
    public HostStatus? Status { get; init; }
    /// <summary>Whether the person wants it running (Start and Stop).</summary>
    public bool Wanted { get; init; }
    /// <summary>When the Linux last said that Servera is on its way to another server; null once it says it is not.</summary>
    public DateTimeOffset? MoveSeen { get; init; }
}

/// <summary>How all of this is written, on the pipe and in the helper's files.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HostRequest))]
[JsonSerializable(typeof(HostReply))]
[JsonSerializable(typeof(HostStatus))]
[JsonSerializable(typeof(HostMark))]
[JsonSerializable(typeof(HostKept))]
public sealed partial class HostJson : JsonSerializerContext;

/// <summary>An enum by its name; null for one that a newer version has made up.</summary>
internal sealed class NameOrNull<T> : JsonConverter<T?> where T : struct, Enum
{
    public override T? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) { reader.Skip(); return null; }
        var name = reader.GetString();
        foreach (var value in Enum.GetValues<T>()) if (Name(value) == name) return value;
        return null;
    }

    public override void Write(Utf8JsonWriter writer, T? value, JsonSerializerOptions options)
    {
        if (value is { } known) writer.WriteStringValue(Name(known)); else writer.WriteNullValue();
    }

    private static string Name(T value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}

/// <summary>The same with a value of its own for what is not known.</summary>
internal abstract class NameOr<T>(T unknown) : JsonConverter<T> where T : struct, Enum
{
    private static readonly NameOrNull<T> Names = new();

    public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => Names.Read(ref reader, type, options) ?? unknown;
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => Names.Write(writer, value, options);
}

internal sealed class PhaseName() : NameOr<HostPhase>(HostPhase.Failed);

internal sealed class ModeName() : NameOr<HostMode>(HostMode.Node);
