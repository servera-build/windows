using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Servera.Core.Host;
using Servera.Host;

// Servera Host (docs/this-pc.md): the program that makes this PC a server and keeps it one. The task at sign-in starts it with
// "serve". Everything else asks that one, as the app does, and is there to try it from a terminal.

const string Help = """
    Servera Host keeps a whole Servera on this PC, in a Linux of its own in WSL2.

      ServeraHost serve                         keeps it up; what the task at sign-in runs
      ServeraHost sign-in on|off                that task
      ServeraHost install [--node NAME] [--cpus N] [--memory GB] [--disk GB]
      ServeraHost status | start | stop | look
      ServeraHost awake on|off                  whether the PC may sleep by itself meanwhile
      ServeraHost token                         what the owner's account is made with, at http://127.0.0.1:8080/setup
      ServeraHost remove [--unread]             deletes the Linux with every project and its data

      --as NAME   another name than Servera, to try it beside one that is there
    """;

var words = args.ToList();
string? Option(string name)
{
    var at = words.IndexOf(name);
    if (at < 0 || at + 1 >= words.Count) return null;
    var value = words[at + 1];
    words.RemoveRange(at, 2);
    return value;
}
int Say(string? problem, string fine = "Done.")
{
    (problem == null ? Console.Out : Console.Error).WriteLine(problem ?? fine);
    return problem == null ? 0 : 1;
}

HostPlace place;
try { place = HostPlace.Of(Option("--as") ?? "Servera"); }
catch (ArgumentException e) { return Say(e.Message); }

async Task<int> Ask(HostRequest request, Func<HostReply, string>? fine = null)
{
    // Asking the Linux first may take half a minute, twice.
    var reply = await HostPipe.Ask(place.Pipe, request, TimeSpan.FromMinutes(2));
    if (reply == null) return Say("Servera Host does not run. Start it with: ServeraHost serve");
    return Say(reply.Error, fine?.Invoke(reply) ?? "Done. How it goes on: ServeraHost status");
}

switch (words)
{
    case ["serve"]: return await Serve(place);
    case ["sign-in", "on"]:
        // Run with "dotnet ServeraHost.dll", the program is dotnet.
        var self = Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? $"\"{Path.Combine(AppContext.BaseDirectory, "ServeraHost.dll")}\" " : "";
        return Say(SignIn.Add(place.Task, Environment.ProcessPath!, $"{self}serve --as {place.Name}") ?? SignIn.Start(place.Task), "Servera Host starts at every sign-in, and has now.");
    case ["sign-in", "off"]: return Say(SignIn.Remove(place.Task), "Servera Host does not start by itself any more. The one that runs stays.");
    case ["install", ..]:
        int? Number(string name, int otherwise) => Option(name) is not { } text ? otherwise : int.TryParse(text, out var number) ? number : null;
        var (node, cpus, memory, disk) = (Option("--node") ?? Environment.MachineName, Number("--cpus", 4), Number("--memory", 8), Number("--disk", 100));
        if (cpus == null || memory == null || disk == null) return Say("--cpus, --memory and --disk take a number");
        var setup = new HostInstall { NodeName = node, Size = new(cpus.Value, memory.Value, disk.Value) };
        return words.Count == 1 ? await Ask(new() { Call = HostCall.Install, Install = setup }) : Say($"What is {words[1]}?");
    case ["status"]:
        return await Ask(new() { Call = HostCall.Status }, reply => JsonSerializer.Serialize(reply.Status!, new HostJson(new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }).HostStatus));
    case ["start"]: return await Ask(new() { Call = HostCall.SetRunning, On = true });
    case ["stop"]: return await Ask(new() { Call = HostCall.SetRunning, On = false });
    case ["look"]: return await Ask(new() { Call = HostCall.Look }, _ => "Looked.");
    case ["awake", "on" or "off"]: return await Ask(new() { Call = HostCall.SetKeepAwake, On = words[1] == "on" }, _ => "Done.");
    case ["token"]: return await Ask(new() { Call = HostCall.SetupToken }, reply => reply.Token!);
    case ["remove"] or ["remove", "--unread"]:
        Console.Write($"This deletes the Linux {place.Name} with every project in it and its data. Nobody can bring it back.\nType {place.Name} to go on: ");
        if (Console.ReadLine() != place.Name) return Say("Nothing was deleted.");
        var status = (await HostPipe.Ask(place.Pipe, new() { Call = HostCall.Status }, TimeSpan.FromSeconds(10)))?.Status;
        return await Ask(new() { Call = words.Count == 2 ? HostCall.RemoveUnread : status?.Mode == HostMode.Node ? HostCall.Remove : HostCall.RemoveInstallation });
    default:
        Console.WriteLine(Help);
        return words is [] or ["help" or "--help"] ? 0 : 1;
}

static async Task<int> Serve(HostPlace place)
{
    // An older Windows gave it a window, which goes with this. A terminal it was started in keeps what is written there.
    if (GetConsoleProcessList(new uint[2], 2) == 1) FreeConsole();

    HostDev? dev = null;
#if DEBUG
    var settings = Path.Combine(place.Folder, "dev.json");
    if (File.Exists(settings)) dev = JsonSerializer.Deserialize<HostDev>(File.ReadAllText(settings), JsonSerializerOptions.Web);
#endif
    using var pc = new Pc();
    using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
    HostService? service = null;
    using var stop = new CancellationTokenSource();
    // The pipe is the proof that no other helper runs: only then is anything read or done.
    var pipe = HostPipe.Serve(place.Pipe, request => service?.Answer(request) ?? Task.FromResult(new HostReply { Error = "Servera Host is starting" }), stop.Token);
    if (pipe.IsFaulted)
    {
        if (pipe.Exception.InnerException is not (IOException or UnauthorizedAccessException)) throw pipe.Exception;
        Console.WriteLine("Servera Host runs already.");
        return 0;
    }
    service = new(place, new Wsl(), pc, new LinuxImage(http, Task.Delay), version, dev);

    // Every minute, and at once when the PC was asleep: then more time has gone by than was waited for.
    while (!pipe.IsCompleted)
    {
        await service.KeepUp();
        var began = DateTimeOffset.UtcNow;
        for (var part = 0; part < 6 && DateTimeOffset.UtcNow - began < TimeSpan.FromSeconds(part * 10 + 20); part++) await Task.WhenAny(pipe, Task.Delay(TimeSpan.FromSeconds(10)));
    }
    await pipe;
    return 0;
}

internal static partial class Program
{
    [LibraryImport("kernel32.dll")]
    private static partial uint GetConsoleProcessList([Out] uint[] processes, uint count);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();
}
