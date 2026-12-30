using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Serialization;

namespace MealPlanning.App;

public sealed record GitHubAsset([property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("browser_download_url")] string Url);
public sealed record GitHubRelease([property: JsonPropertyName("tag_name")] string Tag, [property: JsonPropertyName("assets")] IReadOnlyList<GitHubAsset> Assets);

/// <summary>What differs between a computer and a phone.</summary>
public interface IPlatform
{
    string DataDir { get; }
    /// <summary>The newer version, or null if there is none or this copy cannot update itself.</summary>
    Task<string?> CheckForUpdateAsync();
    /// <summary>Downloads and installs the version found by the last check.</summary>
    Task InstallUpdateAsync(Action<int> progress);
    /// <summary>Stops the phone from switching its screen off while the app is open. Does nothing on a computer.</summary>
    void KeepScreenOn(bool on) { }
}

public static class Updates
{
    public const string Repository = "https://github.com/occamzchainsaw/i-hate-meal-planning";
    const string Latest = "https://api.github.com/repos/occamzchainsaw/i-hate-meal-planning/releases/latest";

    public static Version Current { get; } = typeof(Updates).Assembly.GetName().Version ?? new();
    public static string CurrentText => Current.ToString(3);

    public static HttpClient NewHttp()
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("meal-planning-app");
        return http;
    }

    public static async Task<(string Version, GitHubRelease Release)?> LatestAsync()
    {
        using var http = NewHttp();
        var release = await http.GetFromJsonAsync(Latest, AppJson.Default.GitHubRelease);
        return release is not null && IsNewer(release.Tag, Current) ? (release.Tag.TrimStart('v'), release) : null;
    }

    public static bool IsNewer(string tag, Version current) =>
        Version.TryParse(tag.TrimStart('v'), out var v) && new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) > new Version(current.Major, current.Minor, Math.Max(current.Build, 0));
}
