using Avalonia;
using MealPlanning.App;
using Velopack;
using Velopack.Sources;

namespace MealPlanning.Desktop;

static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Must come first: the installer and the updater start the program with their own arguments.
        VelopackApp.Build().Run();
        App.App.Platform = new DesktopPlatform();
        AppBuilder.Configure<App.App>().UsePlatformDetect().WithInterFont().LogToTrace().StartWithClassicDesktopLifetime(args);
    }
}

sealed class DesktopPlatform : IPlatform
{
    readonly UpdateManager _updates = new(new GithubSource(Updates.Repository, null, false));
    UpdateInfo? _found;

    /// <summary>MEAL_PLANNING_DATA is for trying the app without touching the real data.</summary>
    public string DataDir { get; } = Environment.GetEnvironmentVariable("MEAL_PLANNING_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "i-hate-meal-planning-data");

    public async Task<string?> CheckForUpdateAsync()
    {
        if (!_updates.IsInstalled) return null; // Started from the source code.
        _found = await _updates.CheckForUpdatesAsync();
        return _found?.TargetFullRelease.Version.ToString();
    }

    public async Task InstallUpdateAsync(Action<int> progress)
    {
        if (_found is null) return;
        await _updates.DownloadUpdatesAsync(_found, progress);
        _updates.ApplyUpdatesAndRestart(_found.TargetFullRelease);
    }
}
