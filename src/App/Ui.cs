using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace MealPlanning.App;

/// <summary>The few building blocks every page is made of.</summary>
static class Ui
{
    public const string LightSurface = "#FFFFFF", DarkSurface = "#1B222B";
    static readonly List<(SolidColorBrush Brush, Color Light, Color Dark)> Palette = [];

    /// <summary>Text and lines, and what is behind them. Accent is for selected things, with OnAccent on top of it.</summary>
    public static readonly IBrush Ink = Paint("#16202B", "#E1E7ED"), Muted = Paint("#4A5866", "#A3B0BD"), Ground = Paint("#EEF1F4", "#11161C"), Line = Paint("#CFD6DD", "#38434F"),
        Surface = Paint(LightSurface, DarkSurface), Blue = Paint("#1B4B82", "#8DBBEC"), Tint = Paint("#DCE8F5", "#1D3248"), Accent = Paint("#1B4B82", "#22558F"), OnAccent = Paint("#FFFFFF", "#EDF3F9"),
        Warn = Paint("#FFE9C7", "#46310F"), WarnInk = Paint("#7A3E00", "#FFCF8A"), Marked = Paint("#B5D3F2", "#27496E");

    static SolidColorBrush Paint(string light, string dark)
    {
        var b = new SolidColorBrush(Color.Parse(light));
        Palette.Add((b, b.Color, Color.Parse(dark)));
        return b;
    }

    /// <summary>Changes the colours of everything that is on the screen.</summary>
    public static void UseDark(bool dark)
    {
        foreach (var (brush, l, d) in Palette) brush.Color = dark ? d : l;
    }

    public static TextBlock Text(string text, double size = 15, IBrush? color = null, FontWeight weight = FontWeight.Normal) =>
        new() { Text = text, FontSize = size, Foreground = color ?? Ink, FontWeight = weight, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    public static TextBlock Small(string text, IBrush? color = null) => Text(text, 13, color ?? Muted);
    public static TextBlock Heading(string text) => Text(text, 16, weight: FontWeight.Bold);

    public static StackPanel Column(double gap, params IEnumerable<Control?> children) => Stack(Orientation.Vertical, gap, children);
    public static StackPanel Row(double gap, params IEnumerable<Control?> children) => Stack(Orientation.Horizontal, gap, children);

    static StackPanel Stack(Orientation o, double gap, IEnumerable<Control?> children)
    {
        var p = new StackPanel { Orientation = o, Spacing = gap };
        foreach (var c in children) if (c is not null) p.Children.Add(c);
        return p;
    }

    /// <summary>One control that takes the free width, with others after it.</summary>
    public static DockPanel Fill(Control main, params Control[] right)
    {
        var p = new DockPanel { HorizontalSpacing = 8 };
        foreach (var c in right.Reverse())
        {
            DockPanel.SetDock(c, Dock.Right);
            p.Children.Add(c);
        }
        p.Children.Add(main);
        return p;
    }

    /// <summary>Controls of equal width next to each other.</summary>
    public static UniformGrid Even(double gap, params IEnumerable<Control> children)
    {
        var g = new UniformGrid { Rows = 1, ColumnSpacing = gap };
        g.Children.AddRange(children);
        return g;
    }

    public static Border Card(Control child, Thickness? padding = null) =>
        new() { Background = Surface, CornerRadius = new(10), Padding = padding ?? new(14, 10), Child = child, ClipToBounds = true };

    public static Border Warning(string text) =>
        new() { Background = Warn, CornerRadius = new(8), Padding = new(10, 8), Child = Text(text, 14, WarnInk, FontWeight.SemiBold) };

    /// <summary>A list in one card, with lines between its rows.</summary>
    public static Border Rows(IEnumerable<Control> rows)
    {
        var list = new StackPanel();
        foreach (var r in rows)
            list.Children.Add(list.Children.Count == 0 ? r : new Border { BorderBrush = Line, BorderThickness = new(0, 1, 0, 0), Child = r });
        return Card(list, new(0));
    }

    /// <summary>A button that looks like its content.</summary>
    public static Button Plain(Control content, Action click, string? name = null, IBrush? background = null)
    {
        var b = new Button
        {
            Content = content, Background = background ?? Brushes.Transparent, BorderThickness = default, Padding = new(14, 9), MinHeight = 44, CornerRadius = new(10),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        if (background is not null) b.Classes.Add("keep");
        if (name is not null) AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    static Button Labelled(string text, Action click, IBrush background, IBrush color, IBrush border)
    {
        var b = Plain(new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }, click, text, background);
        b.BorderBrush = border;
        b.BorderThickness = new(1);
        b.MinHeight = 48;
        return b;
    }

    public static Button Primary(string text, Action click) => Labelled(text, click, Accent, OnAccent, Accent);
    public static Button Secondary(string text, Action click) => Labelled(text, click, Surface, Blue, Blue);
    public static Button Choice(string text, bool on, Action click)
    {
        var b = Labelled(text, click, on ? Accent : Surface, on ? OnAccent : Ink, on ? Accent : Line);
        b.Padding = new(6, 9);
        AutomationProperties.SetName(b, on ? text + ", selected" : text);
        return b;
    }

    /// <summary>A text button, such as Remove.</summary>
    public static Button Link(string text, Action click, string? name = null)
    {
        var b = Plain(Text(text, 15, Blue, FontWeight.SemiBold), click, name ?? text);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        b.Padding = new(12, 9);
        return b;
    }

    /// <summary>Asks again before doing something that cannot be undone.</summary>
    public static Button Confirm(string text, string sure, Action click)
    {
        var asked = false;
        Button b = null!;
        b = Secondary(text, () =>
        {
            if (asked) { click(); return; }
            asked = true;
            ((TextBlock)b.Content!).Text = sure;
            ((TextBlock)b.Content!).Foreground = WarnInk;
            b.Background = Warn;
            b.BorderBrush = WarnInk;
        });
        return b;
    }

    public static Button Icon(string path, string name, Action click)
    {
        var b = Plain(Shape(path, Ink), click, name);
        b.Width = b.Height = 44;
        b.Padding = new(10);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(b, name);
        return b;
    }

    public static Avalonia.Controls.Shapes.Path Shape(string path, IBrush color) => new()
    {
        Data = Geometry.Parse(path), Stroke = color, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        Width = 24, Height = 24, Stretch = Stretch.None,
    };

    public const string Back = "M15,5 L8,12 L15,19", Left = Back, Right = "M9,5 L16,12 L9,19", Plus = "M12,5 L12,19 M5,12 L19,12", Gear = "M4,7 L20,7 M4,17 L20,17 M9,4 L9,10 M15,14 L15,20",
        PlanIcon = "M4,6 L20,6 L20,20 L4,20 Z M4,10 L20,10 M9,3 L9,8 M15,3 L15,8", RecipeIcon = "M5,4 L17,4 L19,6 L19,20 L5,20 Z M9,9 L15,9 M9,13 L15,13",
        HomeIcon = "M4,11 L12,4 L20,11 M6,9.5 L6,20 L18,20 L18,9.5 M10,20 L10,14 L14,14 L14,20",
        ShoppingIcon = "M4,6 L5.5,7.5 L8,5 M4,12 L5.5,13.5 L8,11 M4,18 L5.5,19.5 L8,17 M12,6 L20,6 M12,12 L20,12 M12,18 L20,18";

    public static Control Stepper(string what, int value, Action<int> set, int min = 1) => Row(0,
        Step("−", $"Fewer portions of {what}", value > min, () => set(value - 1)),
        new TextBlock { Text = value.ToString(), Width = 40, FontSize = 18, FontWeight = FontWeight.Bold, Foreground = Ink, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        Step("+", $"More portions of {what}", value < 100, () => set(value + 1)));

    static Button Step(string text, string name, bool enabled, Action click)
    {
        var b = Choice(text, false, click);
        AutomationProperties.SetName(b, name);
        b.Width = b.Height = b.MinHeight = 44;
        b.Padding = default;
        b.IsEnabled = enabled;
        return b;
    }

    /// <param name="example">Shown while the box is empty.</param>
    public static TextBox Input(string label, string value = "", bool multiline = false, string? example = null)
    {
        var t = new TextBox
        {
            Text = value, PlaceholderText = example, PlaceholderForeground = Muted, FontSize = 16, MinHeight = multiline ? 140 : 44, Padding = new(12, 10), CornerRadius = new(10), AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, Background = Surface, VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
        };
        AutomationProperties.SetName(t, label);
        return t;
    }

    public static Control Labelled(string label, Control input) => Column(4, Small(label), input);

    /// <summary>For the tests.</summary>
    public static MenuFlyout? LastMenu { get; private set; }

    public static void Menu(Control at, IEnumerable<(string Text, Action Do)> items)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        foreach (var (text, act) in items)
        {
            var i = new MenuItem { Header = text, MinHeight = 44, FontSize = 15 };
            i.Click += (_, _) => act();
            menu.Items.Add(i);
        }
        LastMenu = menu;
        menu.ShowAt(at);
    }

    public static string Day(DateOnly d) => d.ToString("ddd d MMM");
    public static string Portions(int n) => n == 1 ? "1 portion" : $"{n} portions";
    public static string Lower(this Core.MealSlot s) => s.ToString().ToLowerInvariant();
    public static string Minutes(int? m) => m is null ? "" : $"{m} min";
    public static string Join(params string[] parts) => string.Join(", ", parts.Where(p => p != ""));
}
