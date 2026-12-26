using System.Text.RegularExpressions;
using Servera.Core.Host;

namespace Servera.Host;

/// <summary>Where the helper has its things. Not in AppData: what a packaged program writes there is deleted with it (docs/this-pc.md).</summary>
/// <param name="Name">The distribution's name in WSL.</param>
public sealed partial record HostPlace(string Name, string Folder)
{
    /// <summary>Its own name also for the task: the guide for doing it by hand calls the distribution and its task Servera.</summary>
    public string Task => Name + " Host";
    public string Pipe => HostPipe.Name(Name);
    public string State => Path.Combine(Folder, "state.json");
    /// <summary>The distribution's disk, and the mark beside it.</summary>
    public string Linux => Path.Combine(Folder, "linux");
    public string Mark => Path.Combine(Linux, "servera.json");
    /// <summary>There while the distribution is being made, and gone before it first runs.</summary>
    public string Making => Path.Combine(Folder, "making");

    /// <summary>WSL makes this folder in the Start menu at the first start, also for a distribution without an entry there, and leaves it, empty.</summary>
    public string? Menu { get; init; }

    /// <param name="name">Another one than Servera is for trying the helper beside a Servera that is there.</param>
    public static HostPlace Of(string name = "Servera")
    {
        if (!Names().IsMatch(name)) throw new ArgumentException("A name has letters, digits and hyphens");
        return new(name, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "." + name.ToLowerInvariant()))
        {
            Menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), name),
        };
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9-]{0,30}$")]
    private static partial Regex Names();

    /// <summary>Whether a folder of Windows' record (<see cref="IWsl.FolderOf"/>) is ours. One with our name only is somebody else's.</summary>
    public bool Holds(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        if (folder.StartsWith(@"\\?\", StringComparison.Ordinal)) folder = folder[4..];
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Linux)), StringComparison.OrdinalIgnoreCase);
    }
}
