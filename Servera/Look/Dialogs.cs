using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Servera.Core;

namespace Servera.Look;

/// <summary>The system's own dialogs, on our ground and with our buttons.</summary>
internal static class Dialogs
{
    /// <param name="over">Something of the page that asks.</param>
    public static ContentDialog New(FrameworkElement over, string title, object? content = null, string close = "Cancel")
    {
        var name = Text.Say(title, "title", weight: FontWeights.SemiBold, on: Ground.Over);
        AutomationProperties.SetHeadingLevel(name, AutomationHeadingLevel.Level1);
        var dialog = new ContentDialog
        {
            Title = name,
            Content = content is string text ? Said(text, "fg-muted") : content,
            CloseButtonText = close,
            XamlRoot = over.XamlRoot,
            RequestedTheme = over.ActualTheme,
            Background = Inks.Of("surface", Ground.Over),
            BorderBrush = Inks.Of("border-strong"),
            CornerRadius = new(DesignTokens.Corner("dialog")),
            PrimaryButtonStyle = Answer("accent", "accent-hover", "accent-fg"),
            SecondaryButtonStyle = Answer("surface-2", "surface-3", "fg"),
            CloseButtonStyle = Answer("surface-2", "surface-3", "fg"),
        }.Named(title);
        // One ground for all of it.
        dialog.Resources["ContentDialogTopOverlay"] = dialog.Background;
        dialog.Resources["ContentDialogSeparatorThickness"] = new Thickness(0);
        dialog.Resources["ContentDialogCommandSpaceMargin"] = new Thickness(0);
        return dialog;
    }

    public static TextBlock Said(string text, string ink)
    {
        var said = Text.Say(text, ink: ink, on: Ground.Over);
        said.TextWrapping = TextWrapping.Wrap;
        return said;
    }

    private static Style Answer(string ground, string near, string ink)
    {
        var style = new Style(typeof(Button)) { BasedOn = (Style)Application.Current.Resources["Answer"] };
        foreach (var (property, value) in new (DependencyProperty, object)[]
        {
            (Control.BackgroundProperty, Inks.Of(ground, Ground.Over)), (Control.BorderBrushProperty, Inks.Of(near, Ground.Over)), (Control.ForegroundProperty, Inks.Of(ink, Ground.Over)),
            (Control.FontFamilyProperty, Text.Inter), (Control.FontSizeProperty, DesignTokens.Type("body")), (Control.FontWeightProperty, FontWeights.Medium),
        }) style.Setters.Add(new Setter(property, value));
        return style;
    }
}
