using Servera.Core.Log;
using Servera.Look;

namespace Servera.Log;

/// <summary>One request: what was asked, how it went, and what the service wrote meanwhile.</summary>
/// <param name="open">Opens a line of what it wrote.</param>
internal sealed partial class RequestDetail(LogSource source, Action<long> open, Action<string> narrow, Action close, bool beside) : LogSide("Request", narrow, close, beside)
{
    private readonly CancellationTokenSource _stop = new();
    private string? _key;

    public override void Close() => _stop.Cancel();

    /// <param name="request">Null for one that is no longer kept.</param>
    public void Show(EdgeRequest? request)
    {
        var key = request?.Key ?? "";
        if (key == _key) return;
        _key = key;
        Begin();
        Said.Children.Clear();
        Near("Output", Array.Empty<LogLine>(), null, open);
        if (request == null)
        {
            Head("Request");
            Said.Children.Add(Nothing("This request is no longer kept"));
            return;
        }
        Head(LogText.Exact(request.At), Parts.Copy(request.Address, "Copy", On));
        Said.Children.Add(Message($"{request.Method} {request.Path}"));
        Said.Children.Add(Group(request.Facts.Select(fact => Fact(fact.Name, fact.Value, fact.Like))));
        _ = Output(request);
    }

    private async Task Output(EdgeRequest request)
    {
        try
        {
            var read = (await source.Page("", request.Span, limit: 50, stop: _stop.Token)).Read;
            if (_key != request.Key) return;
            var messages = LogMessages.Of(read);
            Near("Output", Enumerable.Range(0, read.Count).Where(messages.Begins).TakeLast(12).Select(i => read[i]).ToArray(), null, open);
        }
        // It says all that is known of the request without them.
        catch (Exception e) when (e is LogUnread or OperationCanceledException) { }
    }
}
