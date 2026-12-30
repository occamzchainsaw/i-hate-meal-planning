using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using MealPlanning.App;

namespace MealPlanning.Droid;

[Activity(Theme = "@style/AppTheme", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Density | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public class MainActivity : AvaloniaMainActivity
{
    /// <summary>The one on the screen. Android can throw it away and make a new one.</summary>
    internal static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
    }

    protected override void OnDestroy()
    {
        if (Current == this) Current = null;
        base.OnDestroy();
    }
}

[Application]
public class MainApplication(nint handle, JniHandleOwnership transfer) : AvaloniaAndroidApplication<App.App>(handle, transfer)
{
    public override void OnCreate()
    {
        App.App.Platform = new AndroidPlatform(this);
        base.OnCreate();
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont();
}

/// <summary>Lets Android's installer read the downloaded update, and nothing else.</summary>
[ContentProvider(["com.occamzchainsaw.ihatemealplanning.updates"], Name = "com.occamzchainsaw.ihatemealplanning.UpdateProvider", Exported = false, GrantUriPermissions = true)]
[MetaData("android.support.FILE_PROVIDER_PATHS", Resource = "@xml/update_paths")]
public class UpdateProvider : AndroidX.Core.Content.FileProvider;

sealed class AndroidPlatform(Context context) : IPlatform
{
    string? _apk;

    public string DataDir => context.FilesDir!.AbsolutePath;

    public void KeepScreenOn(bool on)
    {
        if (on) MainActivity.Current?.Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        else MainActivity.Current?.Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
    }

    public async Task<string?> CheckForUpdateAsync()
    {
        if (await Updates.LatestAsync() is not { } latest) return null;
        _apk = latest.Release.Assets.FirstOrDefault(a => a.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))?.Url;
        return _apk is null ? null : latest.Version;
    }

    /// <summary>Downloads the APK and hands it to Android's installer, which asks the user and refuses a file signed with another key.</summary>
    public async Task InstallUpdateAsync(Action<int> progress)
    {
        if (_apk is null) return;
        var dir = Directory.CreateDirectory(Path.Combine(context.CacheDir!.AbsolutePath, "updates"));
        foreach (var old in dir.GetFiles()) old.Delete();
        var path = Path.Combine(dir.FullName, "update.apk");

        using (var http = Updates.NewHttp())
        using (var response = await http.GetAsync(_apk, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            var size = response.Content.Headers.ContentLength ?? 0;
            using var from = await response.Content.ReadAsStreamAsync();
            using var to = File.Create(path);
            var buffer = new byte[128 * 1024];
            for (int n; (n = await from.ReadAsync(buffer)) > 0;)
            {
                await to.WriteAsync(buffer.AsMemory(0, n));
                if (size > 0) progress((int)(to.Length * 100 / size));
            }
        }

        var uri = AndroidX.Core.Content.FileProvider.GetUriForFile(context, "com.occamzchainsaw.ihatemealplanning.updates", new Java.IO.File(path));
        var install = new Intent(Intent.ActionView);
        install.SetDataAndType(uri, "application/vnd.android.package-archive");
        install.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        context.StartActivity(install);
    }
}
