using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.Windows.Storage.Pickers;
using Servera.Core;

namespace Servera.Look;

/// <summary>Something of a page as a file.</summary>
internal static class Files
{
    /// <summary>Asks where it is to go, and says so when it cannot go there.</summary>
    /// <param name="over">Something of the page that asks.</param>
    /// <param name="kind">What such a file is called, and how its name ends.</param>
    public static async Task Save(FrameworkElement over, string name, string kind, string ending, string failed, Func<string, Task> write)
    {
        try
        {
            var picker = new FileSavePicker(over.XamlRoot.ContentIslandEnvironment.AppWindowId) { SuggestedFileName = Format.FileName(name) };
            picker.FileTypeChoices.Add(kind, new List<string> { ending });
            if (await picker.PickSaveFileAsync() is { Path: var path }) await write(path);
        }
        // Windows says it in its own ways when it cannot even ask.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or COMException) { await Dialogs.New(over, failed, e.Message, close: "OK").ShowAsync(); }
    }
}
