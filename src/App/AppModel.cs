using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using MealPlanning.Core;

namespace MealPlanning.App;

public sealed record Connection(string Server, string Token);

[JsonConverter(typeof(JsonStringEnumConverter<Colours>))]
public enum Colours { System, Light, Dark }

/// <summary>Kept on this device only.</summary>
public sealed record DeviceSettings(Colours Colours);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Connection))]
[JsonSerializable(typeof(DeviceSettings))]
[JsonSerializable(typeof(GitHubRelease))]
sealed partial class AppJson : JsonSerializerContext;

/// <summary>
/// The app's copy of the plan. It is kept on disk, so everything can be read without a connection.
/// Ticks and other shopping list edits are queued and sent later; all other changes need the server.
/// </summary>
public sealed class AppModel
{
    readonly string _dir;
    readonly HttpMessageHandler? _handler;
    readonly SemaphoreSlim _busy = new(1, 1);
    HttpClient? _http;
    PlanState _server = new();
    List<ShoppingMark> _pending = [];

    public AppModel(string dataDir, HttpMessageHandler? handler = null)
    {
        _dir = dataDir;
        _handler = handler;
        Directory.CreateDirectory(dataDir);
        _server = Read("plan.json", CoreJson.Default.PlanState) ?? new();
        _pending = Read("pending.json", CoreJson.Default.ListShoppingMark) ?? [];
        if (Read("connection.json", AppJson.Default.Connection) is { } c) Use(c);
        Colours = Read("settings.json", AppJson.Default.DeviceSettings)?.Colours ?? Colours.System;
        Rebuild();
    }

    public event Action? Changed;

    public Colours Colours { get; private set; }

    public void SetColours(Colours colours)
    {
        Colours = colours;
        Write("settings.json", new(colours), AppJson.Default.DeviceSettings);
    }

    /// <summary>The plan as the user sees it, with edits that are still waiting to be sent.</summary>
    public PlanState Plan { get; private set; } = new();
    public Connection? Connection { get; private set; }
    public bool Online { get; private set; } = true;
    public int Waiting => _pending.Count;
    public ServerInfo? Server { get; private set; }
    public string? Message { get; private set; }

    public void Say(string? message)
    {
        if (Message == message) return;
        Message = message;
        Changed?.Invoke();
    }

    /// <summary>Trades the code shown by the server for a token. Returns what went wrong, or null.</summary>
    public async Task<string?> ConnectAsync(string server, string code)
    {
        server = server.Trim().TrimEnd('/');
        if (!server.Contains("://")) server = "https://" + server;
        if (!Uri.TryCreate(server, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "That is not a valid address.";
        try
        {
            using var http = NewClient(server, null);
            var response = await http.PostAsJsonAsync("/api/pair", new PairRequest(code), CoreJson.Default.PairRequest);
            if (!response.IsSuccessStatusCode) return await ErrorOf(response);
            var token = (await response.Content.ReadFromJsonAsync(CoreJson.Default.PairResponse))!.Token;
            var connection = new Connection(server, token);
            Write("connection.json", connection, AppJson.Default.Connection, secret: true);
            Use(connection);
            await RefreshAsync();
            return null;
        }
        catch (Exception e) when (IsNetwork(e) || e is JsonException)
        {
            return "Could not reach the server at that address.";
        }
    }

    public void Disconnect()
    {
        foreach (var f in new[] { "connection.json", "plan.json", "pending.json" }) File.Delete(Path.Combine(_dir, f));
        Connection = null;
        _http = null;
        _server = new();
        _pending = [];
        Rebuild();
        Changed?.Invoke();
    }

    /// <summary>Sends waiting edits and fetches the plan if it has changed.</summary>
    public async Task RefreshAsync()
    {
        await _busy.WaitAsync();
        try { await SyncAsync(); }
        finally { _busy.Release(); }
    }

    async Task SyncAsync()
    {
        if (_http is not { } http) return;
        var before = (_server, Online, Message, _pending.Count);
        try
        {
            Server = await http.GetFromJsonAsync("/api/info", CoreJson.Default.ServerInfo);
            if (_pending.Count > 0)
            {
                var sending = _pending.ToList();
                using var sent = await http.PostAsJsonAsync("/api/marks", sending, CoreJson.Default.ListShoppingMark);
                sent.EnsureSuccessStatusCode();
                var state = (await sent.Content.ReadFromJsonAsync(CoreJson.Default.PlanState))!;
                if (_http != http) return; // Disconnected in the meantime.
                SetServer(state);
                // Those edited again while they were on their way are still waiting.
                _pending.RemoveAll(sending.Contains);
                Write("pending.json", _pending, CoreJson.Default.ListShoppingMark);
            }
            using var plan = await http.GetAsync($"/api/plan?have={_server.Revision}");
            if (plan.StatusCode != HttpStatusCode.NoContent)
            {
                plan.EnsureSuccessStatusCode();
                var state = (await plan.Content.ReadFromJsonAsync(CoreJson.Default.PlanState))!;
                if (_http != http) return;
                SetServer(state);
            }
            Online = true;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            Message = "The server no longer accepts this device. Disconnect it in Settings and connect it again.";
        }
        catch (Exception e) when (IsNetwork(e) || e is JsonException)
        {
            Online = false;
        }
        Rebuild();
        if (before != (_server, Online, Message, _pending.Count)) Changed?.Invoke();
    }

    /// <summary>Saves a change to the plan. It is built from the newest plan, and again if that changed in the meantime.</summary>
    public async Task<bool> ChangeAsync(Func<PlanState, ChangeSet> build)
    {
        if (_http is not { } http) return false;
        await _busy.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var changes = build(_server) with { BaseRevision = _server.Revision };
                using var response = await http.PostAsJsonAsync("/api/changes", changes, CoreJson.Default.ChangeSet);
                if (response.StatusCode == HttpStatusCode.Conflict)
                {
                    await SyncAsync();
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    Message = await ErrorOf(response);
                    return false;
                }
                SetServer((await response.Content.ReadFromJsonAsync(CoreJson.Default.PlanState))!);
                Online = true;
                Message = null;
                return true;
            }
            Message = "The plan keeps changing. Try again.";
            return false;
        }
        catch (PlanException e)
        {
            Message = e.Message;
            return false;
        }
        catch (Exception e) when (IsNetwork(e) || e is JsonException)
        {
            Online = false;
            Message = "Not saved: no connection to the server. Without it you can only edit the shopping list.";
            return false;
        }
        finally
        {
            _busy.Release();
            Rebuild();
            Changed?.Invoke();
        }
    }

    /// <summary>Edits a shopping list line. Works without a connection.</summary>
    public void Mark(ShoppingMark mark)
    {
        _pending.RemoveAll(m => m.ShoppingDayId == mark.ShoppingDayId && m.Key == mark.Key);
        _pending.Add(mark);
        Write("pending.json", _pending, CoreJson.Default.ListShoppingMark);
        Rebuild();
        Changed?.Invoke();
        _ = RefreshAsync();
    }

    void SetServer(PlanState state)
    {
        _server = state;
        Write("plan.json", state, CoreJson.Default.PlanState);
    }

    void Rebuild() => Plan = _pending.Count == 0 ? _server : PlanChanges.ApplyMarks(_server, _pending);

    void Use(Connection c)
    {
        Connection = c;
        Server = null;
        _http = NewClient(c.Server, c.Token);
    }

    HttpClient NewClient(string server, string? token)
    {
        var http = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
        http.BaseAddress = new Uri(server);
        http.Timeout = TimeSpan.FromSeconds(10);
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    static bool IsNetwork(Exception e) => e is HttpRequestException or TaskCanceledException or IOException;

    static async Task<string> ErrorOf(HttpResponseMessage response)
    {
        try { return (await response.Content.ReadFromJsonAsync(CoreJson.Default.ErrorResponse))!.Error; }
        catch (Exception e) when (e is JsonException or NotSupportedException or NullReferenceException) { return $"The server answered with an error ({(int)response.StatusCode})."; }
    }

    T? Read<T>(string file, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
    {
        var path = Path.Combine(_dir, file);
        try { return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), type) : null; }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    /// <summary>Writes to a second file first, so a crash never leaves half a file.</summary>
    void Write<T>(string file, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, bool secret = false)
    {
        var path = Path.Combine(_dir, file);
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(value, type));
        if (secret && !OperatingSystem.IsWindows()) File.SetUnixFileMode(path + ".new", UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(path + ".new", path, overwrite: true);
    }
}
