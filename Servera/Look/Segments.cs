using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Servera.Core;

namespace Servera.Look;

/// <summary>One of a few that stand side by side. The chosen one lies on a ground of its own.</summary>
internal sealed partial class Segments : UserControl
{
    /// <param name="face">What stands for one of them, in this ink.</param>
    /// <param name="hints">That says no word, so its name comes with the pointer.</param>
    public Segments(string name, Ground on, IReadOnlyList<string> all, int chosen, Action<int> pick, Func<int, string, FrameworkElement> face, bool hints = false)
    {
        var row = new Grid { ColumnSpacing = 2 };
        for (var i = 0; i < all.Count; i++)
        {
            var at = i;
            var button = new ToggleButton { Style = (Style)Application.Current.Resources["Segment"], Background = Inks.Of("segment", on), IsChecked = i == chosen }.Named(all[i]);
            if (hints) ToolTipService.SetToolTip(button, all[i]);
            Dress(button, i);
            button.Click += (_, _) =>
            {
                for (var one = 0; one < all.Count; one++) { var other = (ToggleButton)row.Children[one]; other.IsChecked = one == at; Dress(other, one); }
                pick(at);
            };
            Grid.SetColumn(button, i);
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.Children.Add(button);
        }
        Content = new Border { Padding = new(2), CornerRadius = new(18), Background = Inks.Of("surface-2", on), Child = row }.Named(name);
        IsTabStop = false;

        void Dress(ToggleButton one, int i) => one.Content = face(i, one.IsChecked == true ? "fg" : "fg-muted");
    }

    /// <summary>They are called by words.</summary>
    public Segments(string name, Ground on, IReadOnlyList<string> all, int chosen, Action<int> pick)
        : this(name, on, all, chosen, pick, (i, ink) => Text.Say(all[i], "body", ink, Microsoft.UI.Text.FontWeights.Medium, on)) { }
}
