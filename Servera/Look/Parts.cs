using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Servera.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.ViewManagement;

namespace Servera.Look;

/// <summary>The small parts everything is made of.</summary>
internal static class Parts
{
    /// <summary>A button without a look of its own: what is in it is all there is.</summary>
    public static T Bare<T>(this T button) where T : Button
    {
        button.Style = (Style)Application.Current.Resources["Bare"];
        return button;
    }

    /// <summary>A button in the bar: nothing until the pointer is on it, then a quiet capsule.</summary>
    public static Button Quiet(UIElement content, string name, string? hint = null)
    {
        var button = new Button { Style = (Style)Application.Current.Resources["Quiet"], Content = content, Background = Inks.Of("surface-2") }.Named(name);
        if (hint != null) ToolTipService.SetToolTip(button, hint);
        return button;
    }

    /// <summary>A round button with a sign in it.</summary>
    /// <param name="filled">On a ground of its own.</param>
    public static Button Round(string icon, string name, bool filled = false, double size = 20)
    {
        var ground = new Border { Width = 36, Height = 36, CornerRadius = new(18), Child = Icons.Drawn(icon, size, Inks.Of("fg")) };
        var button = Quiet(ground, name, name);
        if (filled) button.On(ground, "surface-2", "surface-3");
        return button;
    }

    /// <summary>A button with a word in it, on a ground of its own.</summary>
    /// <param name="main">The one thing to do: at most one of a page's.</param>
    /// <param name="away">It leads out of the app.</param>
    public static Button Pill(string word, bool main = false, bool away = false)
    {
        var ink = main ? "accent-fg" : "fg";
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new(16, 0, 16, 0), Children = { Text.Say(word, "body", ink, Microsoft.UI.Text.FontWeights.Medium) } };
        if (away) words.Children.Add(Icons.Drawn(Icons.ArrowUpRight, 16, Inks.Of(main ? ink : "fg-muted")));
        var ground = new Border { CornerRadius = new(18), Height = 36, Child = words };
        return Quiet(ground, word).On(ground, main ? "accent" : "surface-2", main ? "accent-hover" : "surface-3");
    }

    /// <summary>Its ground is always there, and another one under the pointer.</summary>
    private static Button On(this Button button, Border ground, string usual, string near)
    {
        (button.Background, button.Padding, ground.Background) = (Inks.Of(near), new(0), Inks.Of(usual));
        button.PointerEntered += (_, _) => ground.Background = Inks.Of(near);
        button.PointerExited += (_, _) => ground.Background = Inks.Of(usual);
        return button;
    }

    /// <summary>One line to type in.</summary>
    public static TextBox Field(string prompt, Ground on = Ground.Page)
    {
        var field = new TextBox { PlaceholderText = prompt, FontFamily = Text.Inter, FontSize = DesignTokens.Type("body"), MinHeight = 40, Padding = new(14, 9, 8, 9), CornerRadius = new(DesignTokens.Corner("control")), Foreground = Inks.Of("fg", on) }.Named(prompt);
        foreach (var (state, ground, edge) in new[] { ("", "field", "field"), ("PointerOver", "field", "field"), ("Focused", on == Ground.Page ? "bg" : "field", "fg") })
        {
            (field.Resources[$"TextControlBackground{state}"], field.Resources[$"TextControlBorderBrush{state}"]) = (Inks.Of(ground, on), Inks.Of(edge, on));
            (field.Resources[$"TextControlForeground{state}"], field.Resources[$"TextControlPlaceholderForeground{state}"]) = (Inks.Of("fg", on), Inks.Of("fg-subtle", on));
        }
        field.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1.5);
        return field;
    }

    /// <summary>Takes a value away: into the clipboard, and says for a moment that it is there.</summary>
    /// <param name="secret">There is a password in it: Windows keeps it out of the list of what was copied (Win+V) and off the person's other devices.</param>
    public static Button Copy(string value, string name, Ground on, bool secret = false)
    {
        var (copy, done) = (Icons.Drawn(Icons.Copy, 16, Inks.Of("fg-muted", on)), Icons.Drawn(Icons.Check, 16, Inks.Of("fg-muted", on)));
        done.Opacity = 0;
        var button = Quiet(new Grid { Width = 32, Height = 32, Children = { copy, done } }, name, name);
        (button.Background, button.MinHeight, button.VerticalAlignment) = (Inks.Of("surface-2", on), 32, VerticalAlignment.Center);
        var times = 0;
        button.Click += async (_, _) =>
        {
            if (!Take(value, secret)) return;
            var time = ++times;
            Says(true);
            await Task.Delay(1600);
            if (time == times) Says(false);
        };
        return button;

        void Says(bool copied) { (copy.Opacity, done.Opacity) = copied ? (0, 1) : (1, 0); button.Named(copied ? "Copied" : name); }
    }

    /// <summary>Into the clipboard.</summary>
    /// <returns>Whether it is there.</returns>
    public static bool Take(string value, bool secret = false)
    {
        var taken = new DataPackage();
        taken.SetText(value);
        var there = false;
        try
        {
            there = Clipboard.SetContentWithOptions(taken, new() { IsAllowedInHistory = !secret, IsRoamable = !secret });
            // Else it would go with the app.
            if (there) Clipboard.Flush();
        }
        // Another program may be holding it.
        catch (COMException) { }
        return there;
    }

    /// <summary>How the keys came to it, or to something in it; unfocused where they are elsewhere.</summary>
    public static FocusState Keys(this FrameworkElement part)
    {
        var taken = part.XamlRoot == null ? null : FocusManager.GetFocusedElement(part.XamlRoot) as UIElement;
        for (DependencyObject? one = taken; one != null; one = VisualTreeHelper.GetParent(one)) if (one == part) return taken!.FocusState;
        return FocusState.Unfocused;
    }

    /// <summary>What a screen reader calls it.</summary>
    public static T Named<T>(this T element, string name) where T : DependencyObject
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
        return element;
    }

    /// <summary>For what is drawn in the screen's points: when it is there, and again when its window is on a screen with another scale.</summary>
    public static void OnScale(this FrameworkElement element, Action<double> draw)
    {
        XamlRoot? root = null;
        double scale = 0;
        // The root outlives its elements: one that listened on would stay with it.
        element.Loaded += (_, _) => { Leave(); root = element.XamlRoot; root.Changed += Look; Look(root, null); };
        element.Unloaded += (_, _) => Leave();

        void Leave() { if (root != null) root.Changed -= Look; (root, scale) = (null, 0); }
        void Look(XamlRoot sender, XamlRootChangedEventArgs? e) { if (sender.RasterizationScale != scale) draw(scale = sender.RasterizationScale); }
    }

    /// <summary>A state, at a glance.</summary>
    /// <param name="busy">Something is under way: it breathes.</param>
    public static Ellipse Dot(Tone tone, bool busy = false)
    {
        var dot = new Ellipse { Width = 8, Height = 8, Fill = Inks.Of(Inks.Dot(tone)), VerticalAlignment = VerticalAlignment.Center };
        if (busy) Breathe(dot, 1, 0.35, 0.7);
        return dot;
    }

    /// <summary>One bar where a word will be. It breathes, as what is on its way does.</summary>
    /// <param name="width">Without one it is as wide as there is room.</param>
    public static Border Bone(double width, Ground on = Ground.Page, double height = 12)
    {
        var bone = new Border { Width = width, Height = height, CornerRadius = new(height / 2), Background = Inks.Of("surface-3", on), Opacity = 0.7, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        Breathe(bone, 0.55, 1, 0.8);
        return bone;
    }

    /// <summary>From one strength to another and back, for as long as it is there.</summary>
    private static void Breathe(FrameworkElement what, double from, double to, double seconds)
    {
        if (!Motion.On) return;
        var breath = Motion.Story(what, "Opacity", new DoubleAnimation { From = from, To = to, Duration = TimeSpan.FromSeconds(seconds), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        // What never ends goes on without its element too, and costs as much.
        what.Loaded += (_, _) => { if (what.IsLoaded) breath.Begin(); };
        what.Unloaded += (_, _) => breath.Stop();
    }

    public static Rectangle Hairline(Ground on) => new() { Height = 1, Fill = Inks.Of("border", on) };

    /// <summary>What hangs from the bar over the page, and in a small window over its edge.</summary>
    public static Flyout Over(UIElement content, double width) => new()
    {
        Content = content,
        Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
        ShouldConstrainToRootBounds = false,
        FlyoutPresenterStyle = Floating(typeof(FlyoutPresenter), "panel", (Control.PaddingProperty, new Thickness(0)),
            (ScrollViewer.HorizontalScrollModeProperty, ScrollMode.Disabled), (ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled),
            (FrameworkElement.WidthProperty, width), (FrameworkElement.MaxWidthProperty, width), (FrameworkElement.MaxHeightProperty, 560.0)),
    };

    /// <summary>The system's own menu, on our ground.</summary>
    public static MenuFlyout Menu() => new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft, ShouldConstrainToRootBounds = false, MenuFlyoutPresenterStyle = Floating(typeof(MenuFlyoutPresenter), "menu") };

    /// <param name="keys">What does the same: "Ctrl+C".</param>
    public static MenuFlyoutItem Item(string name, Action act, string? keys = null)
    {
        var item = new MenuFlyoutItem { Text = name, FontFamily = Text.Inter, FontSize = DesignTokens.Type("body") };
        if (keys != null) item.KeyboardAcceleratorTextOverride = keys;
        item.Click += (_, _) => act();
        return item;
    }

    /// <summary>One that is on or off, or one of a few of which one is on.</summary>
    public static MenuFlyoutItem Check(string name, bool on, Action act)
    {
        var item = new ToggleMenuFlyoutItem { Text = name, IsChecked = on, FontFamily = Text.Inter, FontSize = DesignTokens.Type("body") };
        // It turns itself around when it is chosen. What it stands for says how it is.
        item.Click += (_, _) => { item.IsChecked = on; act(); };
        return item;
    }

    /// <summary>What lies over the page and is no menu: suggestions, what a pointer means.</summary>
    public static Border Raised(UIElement content, string corner) => new()
    {
        Background = Inks.Of("surface", Ground.Over),
        BorderBrush = Inks.Of("border-strong"),
        BorderThickness = new(1),
        CornerRadius = new(DesignTokens.Corner(corner)),
        Child = content,
        Shadow = new ThemeShadow(),
        Translation = new(0, 0, 16),
    };

    /// <summary>What floats is opaque, a step lighter in the dark.</summary>
    private static Style Floating(System.Type what, string corner, params (DependencyProperty Property, object Value)[] more)
    {
        var look = new Style(what);
        look.Setters.Add(new Setter(Control.BackgroundProperty, Inks.Of("surface", Ground.Over)));
        look.Setters.Add(new Setter(Control.BorderBrushProperty, Inks.Of("border-strong")));
        look.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        look.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(DesignTokens.Corner(corner))));
        foreach (var (property, value) in more) look.Setters.Add(new Setter(property, value));
        return look;
    }
}

/// <summary>How things change over: with the dashboard's times and curve, or at once where Windows has animations turned off.</summary>
internal static class Motion
{
    public static bool On => new UISettings().AnimationsEnabled;

    /// <param name="time">"press", "surface", "panel": the design tokens' times. Without one it is there at once.</param>
    /// <param name="from">Where it starts, if not where it is. What was moved here before holds its last value, whatever is set on it.</param>
    public static Task To(DependencyObject what, string property, double to, string? time = null, double? from = null)
    {
        var way = new DoubleAnimationUsingKeyFrames { EnableDependentAnimation = true };
        if (from is { } start) way.KeyFrames.Add(new DiscreteDoubleKeyFrame { Value = start, KeyTime = TimeSpan.Zero });
        // The curve is the tokens' "out-soft".
        way.KeyFrames.Add(new SplineDoubleKeyFrame { Value = to, KeyTime = On && time != null ? DesignTokens.Duration(time) : TimeSpan.Zero, KeySpline = new() { ControlPoint1 = new(0.22, 1), ControlPoint2 = new(0.36, 1) } });
        var done = new TaskCompletionSource();
        var story = Story(what, property, way);
        story.Completed += (_, _) => done.TrySetResult();
        story.Begin();
        return done.Task;
    }

    /// <summary>What was just put in its place is on the screen.</summary>
    public static Task Seen()
    {
        var (seen, frames) = (new TaskCompletionSource(), 0);
        CompositionTarget.Rendering += Next;
        return seen.Task;

        void Next(object? sender, object e)
        {
            if (++frames < 3) return;
            CompositionTarget.Rendering -= Next;
            seen.SetResult();
        }
    }

    public static Storyboard Story(DependencyObject what, string property, Timeline way)
    {
        Storyboard.SetTarget(way, what);
        Storyboard.SetTargetProperty(way, property);
        return new() { Children = { way } };
    }
}
