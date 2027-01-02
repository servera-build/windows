using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Servera.Core;
using Servera.Core.Log;
using Servera.Look;
using Windows.System;

namespace Servera.Log;

/// <summary>The lines of a search as a file, or in the clipboard: all of its span, not only what the list has read.</summary>
/// <param name="name">What the file is called after.</param>
/// <param name="total">How many lines there are, once that is known.</param>
internal sealed class LogDownload(FrameworkElement page, string name, ILogSource source, LogFeed feed, int? total)
{
    private static readonly string[] Formats = ["Text", "JSON", "CSV"];
    private readonly TextBlock _says = Dialogs.Said("", "fg-muted").Digits(), _failed = Dialogs.Said("", "danger");
    private readonly CancellationTokenSource _stop = new();
    private LogFormat _format;
    private Segments _formats = null!;
    private ContentDialog _dialog = null!;
    /// <summary>The lines as they are to be written, once they are all there.</summary>
    private (string Text, int Lines)? _written;

    /// <returns>What to say of it afterwards, if there is something.</returns>
    public async Task<string?> Show()
    {
        _formats = new("Format", Ground.Over, Formats, 0, one => _format = (LogFormat)one);
        _failed.Visibility = Visibility.Collapsed;
        _dialog = Dialogs.New(page, "Download", new StackPanel { Width = 380, Spacing = 16, Children = { _formats, _says, _failed } });
        (_dialog.PrimaryButtonText, _dialog.SecondaryButtonText) = ("Download", "Copy");
        (_dialog.IsPrimaryButtonEnabled, _dialog.IsSecondaryButtonEnabled) = (total != 0, total != 0);
        var copies = false;
        _dialog.PrimaryButtonClick += (sender, e) => { e.Cancel = true; copies = false; _ = Read(); };
        _dialog.SecondaryButtonClick += (sender, e) => { e.Cancel = true; copies = true; _ = Read(); };
        _dialog.KeyDown += (sender, e) =>
        {
            // On a button it is that one's.
            if (e.Key != VirtualKey.Enter || !_dialog.IsPrimaryButtonEnabled || FocusManager.GetFocusedElement(page.XamlRoot) is Button) return;
            e.Handled = true;
            copies = false;
            _ = Read();
        };
        Say(null);
        await _dialog.ShowAsync();
        _stop.Cancel();
        if (_written is not var (text, lines)) return null;
        return copies ? Parts.Take(text.Replace("\n", "\r\n")) ? $"{Format.Plural(lines, "line")} copied" : "The clipboard is in use by another program" : await Save(text);
    }

    private void Say(int? read)
    {
        int? all = total is { } there ? Math.Min(there, LogFile.Most) : null;
        _says.Text = read is { } n && all > 1000 ? $"{Format.Count(n)} of {Format.Plural(all.Value, "line")}"
            : all == null ? feed.Span.Name(DateTimeOffset.Now)
            : $"{(total > LogFile.Most ? $"The newest {Format.Count(LogFile.Most)} of {Format.Count(total.Value)} lines" : Format.Plural(all.Value, "line"))} · {feed.Span.Name(DateTimeOffset.Now)}";
    }

    private async Task Read()
    {
        (_dialog.IsPrimaryButtonEnabled, _dialog.IsSecondaryButtonEnabled, _formats.IsEnabled, _failed.Visibility) = (false, false, false, Visibility.Collapsed);
        Say(0);
        try
        {
            var format = _format;
            var lines = await LogFile.All(source, feed.Q, feed.Span, n => Say(n), _stop.Token);
            _written = (await Task.Run(() => LogFile.Written(lines, format), _stop.Token), lines.Count);
            _dialog.Hide();
        }
        catch (OperationCanceledException) { }
        catch (LogUnread e)
        {
            (_failed.Text, _failed.Visibility) = (e.Message, Visibility.Visible);
            (_dialog.IsPrimaryButtonEnabled, _dialog.IsSecondaryButtonEnabled, _formats.IsEnabled) = (true, true, true);
            Say(null);
        }
    }

    private async Task<string?> Save(string text)
    {
        var picker = new FileSavePicker(page.XamlRoot.ContentIslandEnvironment.AppWindowId) { SuggestedFileName = LogFile.Name(name, DateTimeOffset.Now) };
        picker.FileTypeChoices.Add(Formats[(int)_format], new List<string> { LogFile.Ending(_format) });
        if (await picker.PickSaveFileAsync() is not { Path: var path }) return null;
        try { await File.WriteAllTextAsync(path, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Dialogs.New(page, "The log could not be saved", e.Message, close: "OK").ShowAsync(); }
        return null;
    }
}
