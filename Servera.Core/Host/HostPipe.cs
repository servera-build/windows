using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Servera.Core.Host;

/// <summary>
/// How the app and the terminal reach the helper: a named pipe that only this Windows user can open. One line of JSON asks,
/// one answers (<see cref="HostRequest"/>, <see cref="HostReply"/>).
/// </summary>
public static class HostPipe
{
    private const int Longest = 1 << 20;
    private const PipeOptions Mine = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    /// <summary>Every user of the PC may have a helper.</summary>
    public static string Name(string distribution = "Servera") => $"build.servera.host.{distribution}.{Environment.UserName}";

    /// <summary>Null when no helper runs, or it did not answer in time.</summary>
    public static async Task<HostReply?> Ask(string name, HostRequest request, TimeSpan limit, CancellationToken cancel = default)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        late.CancelAfter(limit);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, Mine);
            await pipe.ConnectAsync(TimeSpan.FromSeconds(2), late.Token);
            await Write(pipe, request, HostJson.Default.HostRequest, late.Token);
            return await Read(pipe, HostJson.Default.HostReply, late.Token);
        }
        catch (Exception e) when (e is TimeoutException or IOException or JsonException or UnauthorizedAccessException || e is OperationCanceledException && !cancel.IsCancellationRequested) { return null; }
    }

    /// <summary>Answers until <paramref name="stop"/>. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when another helper has the name.</summary>
    public static async Task Serve(string name, Func<HostRequest, Task<HostReply>> answer, CancellationToken stop)
    {
        var first = PipeOptions.FirstPipeInstance;
        while (!stop.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, Mine | first);
            first = PipeOptions.None;
            try { await pipe.WaitForConnectionAsync(stop); }
            catch (Exception e) when (e is IOException or OperationCanceledException) { await pipe.DisposeAsync(); continue; }
            _ = Talk(pipe, answer);
        }
    }

    private static async Task Talk(NamedPipeServerStream pipe, Func<HostRequest, Task<HostReply>> answer)
    {
        await using var _ = pipe;
        try
        {
            HostReply reply;
            try
            {
                using var late = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                reply = await Read(pipe, HostJson.Default.HostRequest, late.Token) is { } request ? await answer(request) : new() { Error = "Nothing was asked" };
            }
            catch (JsonException) { reply = new() { Error = "The request could not be read" }; }
            using var slow = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await Write(pipe, reply, HostJson.Default.HostReply, slow.Token);
            // What was written is lost when the pipe is closed before it was read.
            await pipe.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, slow.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException) { } // who asked is gone
    }

    private static async Task Write<T>(Stream pipe, T value, JsonTypeInfo<T> type, CancellationToken cancel) =>
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, type) + "\n"), cancel);

    private static async Task<T?> Read<T>(Stream pipe, JsonTypeInfo<T> type, CancellationToken cancel) where T : class
    {
        using var line = new MemoryStream();
        var part = new byte[4096];
        while (await pipe.ReadAsync(part, cancel) is > 0 and var count)
        {
            line.Write(part, 0, count);
            if (part[count - 1] == '\n') return JsonSerializer.Deserialize(line.GetBuffer().AsSpan(0, (int)line.Length), type);
            if (line.Length > Longest) throw new JsonException("too long");
        }
        return null;
    }
}
