using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace MealPlanning.App;

public sealed class App : Application
{
    public const string Name_ = "I hate meal planning";

    /// <summary>Set by the program for the computer or the phone before the app starts.</summary>
    public static IPlatform Platform { get; set; } = null!;

    public override void Initialize()
    {
        // The app is in English, so its dates and numbers are too.
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Name = Name_;
        Styles.Add(new FluentTheme());
        // Behind the app, which on a phone includes the bars at the top and bottom of the screen.
        foreach (var (variant, surface) in new[] { (ThemeVariant.Light, Ui.LightSurface), (ThemeVariant.Dark, Ui.DarkSurface) })
        {
            var brush = SolidColorBrush.Parse(surface); // The phone's bars only take this kind of brush.
            Resources.ThemeDictionaries[variant] = new ResourceDictionary { ["SystemRegionBrush"] = brush, ["SystemControlBackgroundAltHighBrush"] = brush, ["TextControlBackgroundPointerOver"] = brush, ["TextControlBackgroundFocused"] = brush };
        }
        void Repaint() => Ui.UseDark(ActualThemeVariant == ThemeVariant.Dark);
        ActualThemeVariantChanged += (_, _) => Repaint();
        Repaint();
        Styles.Add(new Style(x => x.OfType<Button>().Class(":disabled")) { Setters = { new Setter(Visual.OpacityProperty, 0.45) } });
        // Buttons with their own colour keep it when pointed at, and only get a little paler.
        foreach (var state in new[] { ":pointerover", ":pressed", ":disabled" })
        {
            Styles.Add(new Style(x => x.OfType<Button>().Class("keep").Class(state).Template().OfType<ContentPresenter>())
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, new Avalonia.Data.TemplateBinding(TemplatedControl.BackgroundProperty)), new Setter(ContentPresenter.BorderBrushProperty, new Avalonia.Data.TemplateBinding(TemplatedControl.BorderBrushProperty)) },
            });
            if (state != ":disabled") Styles.Add(new Style(x => x.OfType<Button>().Class("keep").Class(state)) { Setters = { new Setter(Visual.OpacityProperty, 0.88) } });
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        AppModel? model = null;
        Shell View()
        {
            var shell = new Shell(model ??= new AppModel(Platform.DataDir), Platform);
            _ = shell.CheckForUpdateAsync();
            return shell;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new Window { Title = Name_, Width = 1280, Height = 860, MinWidth = 360, MinHeight = 480, Content = View(), Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://MealPlanning.App/icon.png"))) };
            window.Activated += (_, _) => _ = model?.RefreshAsync();
            desktop.MainWindow = window;
        }
        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            activity.MainViewFactory = View;
            if (this.TryGetFeature<IActivatableLifetime>() is { } life) life.Activated += (_, _) => _ = model?.RefreshAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
