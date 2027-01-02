using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Servera.Core;
using Servera.Core.Model;
using Servera.Look;
using Windows.System;

namespace Servera.Frame;

/// <summary>The person, at the end of the bar, and what is theirs wherever they are.</summary>
internal sealed partial class PersonMenu : UserControl
{
    private const Ground On = Ground.Over;
    private static readonly Uri Guides = new("https://github.com/servera-build/servera/tree/main/docs/guides");

    private readonly Installation _installation;
    private readonly Route _route;
    private readonly Button _button;
    private readonly Flyout _menu;
    private readonly ContentControl _rows = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };

    public PersonMenu(Installation installation, Route route)
    {
        (_installation, _route) = (installation, route);
        Content = _button = Parts.Quiet(new Grid(), "Account");
        _menu = Parts.Over(_rows, 264);
        _menu.Opening += (_, _) => _rows.Content = Rows();
        _button.Flyout = _menu;
        Refresh();
    }

    public void Refresh()
    {
        _button.Content = new Grid { Padding = new(4), Children = { Picture(28, Ground.Page) } };
        ToolTipService.SetToolTip(_button, _installation.Me?.User.Called);
    }

    /// <summary>The first letters of their name.</summary>
    private Grid Picture(double size, Ground on)
    {
        var letters = Text.Say(_installation.Me?.User.Letters ?? "", "body", "fg-muted", FontWeights.SemiBold, on);
        (letters.FontSize, letters.IsTextScaleFactorEnabled, letters.HorizontalAlignment) = (size * 0.44, false, HorizontalAlignment.Center);
        return new Grid { Width = size, Height = size, CornerRadius = new(size / 2), Background = Inks.Of("surface-3", on), Children = { letters } };
    }

    private StackPanel Rows()
    {
        var all = new StackPanel { XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        var user = _installation.Me?.User;
        var who = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { Text.Say(user?.Called ?? "Account", weight: FontWeights.SemiBold, on: On) } };
        if (user?.Email is { } address && address != user.Called) who.Children.Add(Text.Say(address, "caption", "fg-muted", on: On));
        Grid.SetColumn(who, 1);
        var person = new Grid { ColumnSpacing = 12, Padding = new(0, 4, 0, 4), ColumnDefinitions = { new() { Width = GridLength.Auto }, new() { Width = new(1, GridUnitType.Star) } }, Children = { Picture(36, On), who } };
        all.Children.Add(Part(Row(person, user?.Called ?? "Account", () => _route.Home(HomePlace.Settings))));
        all.Children.Add(Looks());
        all.Children.Add(Parts.Hairline(On));
        var guides = new Grid { Children = { Text.Say("Guides", on: On) } };
        var leaves = Icons.Drawn(Icons.ArrowUpRight, 16, Inks.Of("fg-subtle", On));
        leaves.HorizontalAlignment = HorizontalAlignment.Right;
        guides.Children.Add(leaves);
        all.Children.Add(Part(Row(guides, "Guides", () => _ = Launcher.LaunchUriAsync(Guides))));
        return all;
    }

    private static StackPanel Part(UIElement row) => new() { Padding = new(6), Children = { row } };

    private Button Row(FrameworkElement content, string name, Action then)
    {
        var row = Parts.Quiet(new Grid { Padding = new(10, 6, 10, 6), Children = { content } }, name);
        (row.HorizontalAlignment, row.CornerRadius, row.Background, row.MinHeight) = (HorizontalAlignment.Stretch, new(DesignTokens.Corner("xs")), Inks.Of("surface-2", On), 32);
        row.Click += (_, _) => { _menu.Hide(); then(); };
        return row;
    }

    /// <summary>Light, dark, or as Windows is. The menu stays open, so that all three can be seen.</summary>
    private static Segments Looks()
    {
        var all = new[] { (Appearance.Light, "Light", Icons.Sun), (Appearance.Dark, "Dark", Icons.Moon), (Appearance.Automatic, "Automatic", Icons.Monitor) };
        var (names, chosen) = (all.Select(one => one.Item2).ToArray(), Array.FindIndex(all, one => one.Item1 == Kept.Now.Appearance));
        FrameworkElement Face(int i, string ink) => Icons.Drawn(all[i].Item3, 16, Inks.Of(ink, On));
        return new Segments("Appearance", On, names, chosen, i => Kept.Keep(kept => kept with { Appearance = all[i].Item1 }), Face, hints: true) { Margin = new(6) };
    }
}
