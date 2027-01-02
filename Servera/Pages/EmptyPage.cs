using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Servera.Look;

namespace Servera.Pages;

/// <summary>A page that has nothing to show, and says why.</summary>
internal sealed partial class EmptyPage : UserControl
{
    /// <param name="way">Where to go from here.</param>
    public EmptyPage(string title, string? text = null, (string Name, Action Go)? way = null)
    {
        var words = new StackPanel { Spacing = 6, Margin = new(20, 0, 20, 0), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        foreach (var said in new[] { Text.Say(title, "title", weight: FontWeights.SemiBold), text == null ? null : Text.Say(text, "body", "fg-muted") }.OfType<TextBlock>())
        {
            (said.HorizontalAlignment, said.TextAlignment, said.TextWrapping) = (HorizontalAlignment.Center, TextAlignment.Center, TextWrapping.Wrap);
            words.Children.Add(said);
        }
        if (way is var (name, go))
        {
            var button = Parts.Pill(name);
            (button.HorizontalAlignment, button.Margin) = (HorizontalAlignment.Center, new(0, 14, 0, 0));
            button.Click += (_, _) => go();
            words.Children.Add(button);
        }
        Content = words;
    }

    /// <summary>A place whose page this app does not have yet.</summary>
    public static EmptyPage Coming(string name) => new(name, "This page is not in the Windows app yet.");
}
