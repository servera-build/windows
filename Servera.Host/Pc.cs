using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Servera.Host;

/// <summary>The PC as the helper needs it. The tests put one of their own here.</summary>
public interface IPc
{
    DateTimeOffset Now { get; }
    Task Wait(TimeSpan time);
    /// <summary>The program that has a port of this PC's loopback; null when it is free.</summary>
    string? Holder(int port);
    /// <summary>What <c>/healthz</c> at this PC's port says; null when nothing answers there.</summary>
    Task<string?> Health(int port);
    long FreeBytes(string folder);
    /// <summary>Keeps the PC from sleeping by itself. The person can still close the lid.</summary>
    void KeepAwake(bool on);
}

public sealed partial class Pc : IPc, IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
    private nint request;
    private bool awake;

    public DateTimeOffset Now => DateTimeOffset.UtcNow;
    public Task Wait(TimeSpan time) => Task.Delay(time);
    public long FreeBytes(string folder) => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;

    public async Task<string?> Health(int port)
    {
        try
        {
            using var answer = await http.GetAsync($"http://127.0.0.1:{port}/healthz");
            return answer.IsSuccessStatusCode ? await answer.Content.ReadAsStringAsync() : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return null; }
    }

    // Ports

    public string? Holder(int port) => Listener(port) is { } id ? Owner(id) : null;

    private static string Owner(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return Called(process.ProcessName);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return "another program"; }
    }

    /// <summary>A program as a person knows it.</summary>
    public static string Called(string process) => process switch
    {
        "wslrelay" or "wslhost" => "another Linux in WSL",
        "com.docker.backend" => "Docker Desktop",
        "System" => "a web service of Windows",
        _ => process,
    };

    /// <summary>
    /// The process that listens where 127.0.0.1 or ::1 leads. Not asked by binding: that also fails for a while after ours had
    /// the port.
    /// </summary>
    private static unsafe int? Listener(int port)
    {
        foreach (var (family, row, address, length, number, owner) in new[] { (2, 24, 4, 4, 8, 20), (23, 56, 0, 16, 20, 52) })
        {
            var size = 0;
            GetExtendedTcpTable(null, ref size, 0, family, ListenersWithProcess, 0);
            for (var tries = 0; tries < 5; tries++)
            {
                size += 4096; // it may grow between the two calls
                var table = new byte[size];
                uint result;
                fixed (byte* start = table) result = GetExtendedTcpTable(start, ref size, 0, family, ListenersWithProcess, 0);
                if (result == TooSmall) continue;
                if (result != 0) break;
                var count = BitConverter.ToInt32(table, 0);
                for (var i = 0; i < count; i++)
                {
                    var one = table.AsSpan(4 + i * row, row);
                    if (BinaryPrimitives.ReadUInt16BigEndian(one[number..]) != port) continue;
                    var at = new System.Net.IPAddress(one.Slice(address, length));
                    if (System.Net.IPAddress.IsLoopback(at) || at.Equals(System.Net.IPAddress.Any) || at.Equals(System.Net.IPAddress.IPv6Any)) return BitConverter.ToInt32(one[owner..]);
                }
                break;
            }
        }
        return null;
    }

    private const int ListenersWithProcess = 3;
    private const uint TooSmall = 122;

    [LibraryImport("iphlpapi.dll")]
    private static unsafe partial uint GetExtendedTcpTable(byte* table, ref int size, int order, int family, int kind, uint reserved);

    // Sleep

    public void KeepAwake(bool on)
    {
        lock (http) Keep(on);
    }

    private void Keep(bool on)
    {
        if (on == awake) return;
        if (request == 0)
        {
            var reason = new Reason { Flags = SimpleText, Text = Marshal.StringToHGlobalUni("This PC is a Servera server") };
            request = PowerCreateRequest(in reason);
            Marshal.FreeHGlobal(reason.Text);
            if (request is 0 or -1) { request = 0; return; } // tried again with the next look
        }
        if (on ? PowerSetRequest(request, SystemRequired) : PowerClearRequest(request, SystemRequired)) awake = on;
    }

    public void Dispose()
    {
        KeepAwake(false);
        http.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Reason
    {
        public uint Version, Flags;
        public nint Text;
        private readonly nint more1, more2; // the union's other part is longer
        private readonly nint more3;
    }

    private const uint SimpleText = 1;
    private const int SystemRequired = 1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint PowerCreateRequest(in Reason reason);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerSetRequest(nint request, int kind);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerClearRequest(nint request, int kind);
}
