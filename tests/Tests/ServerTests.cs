using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using MealPlanning.Core;
using MealPlanning.Server;
using Microsoft.AspNetCore.Builder;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using static MealPlanning.Tests.Sample;

namespace MealPlanning.Tests;

/// <summary>Runs the real server on two free ports with its own database.</summary>
public sealed class ServerTests : IAsyncLifetime
{
    readonly string _dir = Directory.CreateTempSubdirectory("meal-planning-").FullName;
    readonly int _appPort = FreePort(), _claudePort = FreePort();
    Store _store = null!;
    WebApplication _app = null!;
    HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _store = new Store(_dir);
        _app = PlanServer.Build([], _store, _appPort, _claudePort);
        await _app.StartAsync();
        _http = Client(_appPort, _store.AppToken);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    static HttpClient Client(int port, string? token)
    {
        var http = new HttpClient { BaseAddress = new($"http://127.0.0.1:{port}") };
        if (token is not null) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    static ChangeSet Everything(long? based = null) => Plan() is var p
        ? new() { BaseRevision = based, Recipes = p.Recipes, Cookings = p.Cookings, Meals = p.Meals, ShoppingDays = p.ShoppingDays } : null!;

    [Fact]
    public async Task Both_ports_refuse_requests_without_the_right_token()
    {
        async Task<HttpStatusCode> Get(int port, string? token, string path) => (await Client(port, token).GetAsync(path)).StatusCode;
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(_appPort, null, "/api/plan"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(_appPort, _store.ClaudeToken, "/api/plan"));
        Assert.Equal(HttpStatusCode.NotFound, await Get(_appPort, _store.AppToken, "/mcp"));
        // The public port gives nothing away, not even with the app's token.
        foreach (var path in new[] { "/api/plan", "/api/pair", "/api/info", "/", "/mcp/../api/plan", "/mcpx" })
            Assert.Equal(HttpStatusCode.Unauthorized, await Get(_claudePort, _store.AppToken, path));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(_claudePort, null, "/mcp"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get(_claudePort, _store.AppToken, "/mcp"));
        Assert.Equal(HttpStatusCode.OK, await Get(_appPort, _store.AppToken, "/api/plan"));
    }

    [Fact]
    public async Task Changes_are_saved_and_survive_a_restart()
    {
        var saved = await (await _http.PostAsJsonAsync("/api/changes", Everything(0), CoreJson.Default.ChangeSet)).Content.ReadFromJsonAsync(CoreJson.Default.PlanState);
        Assert.Equal(1, saved!.Revision);
        var line = Shopping.List(saved, ShopWed)[0];
        await _http.PostAsJsonAsync("/api/marks", [Shopping.Tick(saved, ShopWed, line, true, DateTimeOffset.UtcNow)], CoreJson.Default.ListShoppingMark);

        var again = new Store(_dir).State;
        Assert.Equal(2, again.Revision);
        Assert.Empty(PlanCheck.Problems(again));
        Assert.Equal(6, again.Meals.Count);
        Assert.True(Shopping.List(again, ShopWed)[0].Checked);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.GetAsync("/api/plan?have=2")).StatusCode);
    }

    [Fact]
    public void Things_never_bought_survive_a_restart()
    {
        _store.Apply(new ChangeSet { DontBuy = ["Water", "Salt"] });
        Assert.Equal(["Salt", "Water"], new Store(_dir).State.DontBuy.Order());
        _store.Apply(new ChangeSet { BuyAgain = ["SALT"] });
        Assert.Equal(["Water"], new Store(_dir).State.DontBuy);
    }

    [Fact]
    public async Task Changes_made_on_an_old_plan_or_with_an_error_are_refused_whole()
    {
        _store.Apply(Everything());
        Assert.Equal(HttpStatusCode.Conflict, (await _http.PostAsJsonAsync("/api/changes", Everything(0), CoreJson.Default.ChangeSet)).StatusCode);
        var bad = new ChangeSet { DeleteCookings = [Session.Id], Recipes = [Curry with { Portions = 0 }] };
        var response = await _http.PostAsJsonAsync("/api/changes", bad, CoreJson.Default.ChangeSet);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("portions", (await response.Content.ReadFromJsonAsync(CoreJson.Default.ErrorResponse))!.Error);
        Assert.Single(new Store(_dir).State.Cookings);
    }

    [Fact]
    public async Task A_pairing_code_works_once_and_dies_after_five_wrong_tries()
    {
        async Task<HttpResponseMessage> Try(string c) => await Client(_appPort, null).PostAsJsonAsync("/api/pair", new PairRequest(c), CoreJson.Default.PairRequest);
        var code = new Store(_dir).NewPairingCode(DateTimeOffset.UtcNow);
        var ok = await Try($" {code[..4].ToLowerInvariant()}-{code[4..]}");
        Assert.Equal(_store.AppToken, (await ok.Content.ReadFromJsonAsync(CoreJson.Default.PairResponse))!.Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await Try(code)).StatusCode);

        code = _store.NewPairingCode(DateTimeOffset.UtcNow);
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.Forbidden, (await Try("WRONG")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Try(code)).StatusCode);

        code = _store.NewPairingCode(DateTimeOffset.UtcNow.AddMinutes(-11));
        Assert.Equal(HttpStatusCode.Forbidden, (await Try(code)).StatusCode);
    }

    async Task<McpClient> Claude() => await McpClient.CreateAsync(new HttpClientTransport(new()
    {
        Endpoint = new($"http://127.0.0.1:{_claudePort}/mcp"),
        AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + _store.ClaudeToken },
    }));

    static string Text(CallToolResult r) => string.Concat(r.Content.OfType<TextContentBlock>().Select(c => c.Text));

    static Dictionary<string, object?> Args(string json) => JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;

    const string Week = """
        {
          "from": "2030-01-07", "to": "2030-01-13",
          "newRecipes": [{ "name": "Chilli", "portions": 3, "ingredients": [{ "name": "Beans", "amount": 400, "unit": "g" }], "steps": ["Cook."] }],
          "cookings": [{ "date": "2030-01-07", "readyBy": "Dinner", "items": [
            { "key": "chilli", "recipe": "chilli", "portions": 3 }, { "key": "rice", "name": "Rice", "portions": 2, "amountPerPortion": 60, "unit": "g" }] }],
          "meals": [
            { "date": "2030-01-07", "slot": "Dinner", "parts": [{ "kind": "Cooked", "cooked": "chilli" }, { "kind": "Cooked", "cooked": "rice" }] },
            { "date": "2030-01-08", "slot": "Dinner", "parts": [{ "kind": "Cooked", "cooked": "chilli" }, { "kind": "Cooked", "cooked": "rice" }] },
            { "date": "2030-01-09", "slot": "Lunch", "parts": [{ "kind": "Item", "name": "Bread", "amount": 80, "unit": "g" }] }],
          "shoppingDays": ["2030-01-07"]
        }
        """;

    [Fact]
    public async Task Claude_can_save_a_whole_week_in_one_call()
    {
        _store.Apply(Everything());
        await using var claude = await Claude();
        Assert.Contains("save_plan", (await claude.ListToolsAsync()).Select(t => t.Name));

        var result = await claude.CallToolAsync("save_plan", Args(Week));
        Assert.True(result.IsError is not true, Text(result));
        Assert.Contains("Chilli: 1 portion without a meal", Text(result));

        var s = _store.State;
        Assert.Equal(6 + 3, s.Meals.Count);
        Assert.Equal(400, Shopping.List(s, s.ShoppingDays.Single(d => d.Date.Day == 7)).Single(l => l.Name == "Beans").Amount);

        // Saving the same week again replaces it and keeps the ticks on its list.
        var day = s.ShoppingDays.Single(d => d.Date.Day == 7);
        _store.ApplyMarks([Shopping.Tick(s, day, Shopping.List(s, day).Single(l => l.Name == "Rice"), true, DateTimeOffset.UtcNow)]);
        var args = Args(Week);
        args.Remove("newRecipes");
        result = await claude.CallToolAsync("save_plan", args);
        Assert.True(result.IsError is not true, Text(result));
        s = _store.State;
        Assert.Equal((9, 2), (s.Meals.Count, s.Cookings.Count));
        Assert.True(Shopping.List(s, day).Single(l => l.Name == "Rice").Checked);
        Assert.DoesNotContain(PlanCheck.Problems(s), p => p.Kind == ProblemKind.CookingGone);
    }

    [Fact]
    public async Task A_bad_week_from_Claude_changes_nothing_and_says_why()
    {
        _store.Apply(Everything());
        await using var claude = await Claude();
        var before = _store.State.Revision;
        var result = await claude.CallToolAsync("save_plan", Args(Week.Replace("\"cooked\": \"rice\"", "\"cooked\": \"pasta\"")));
        Assert.True(result.IsError);
        Assert.Contains("pasta", Text(result));
        Assert.Equal(before, _store.State.Revision);
        Assert.Equal(2, new Store(_dir).State.Recipes.Count);
    }

    [Fact]
    public async Task Every_tool_answers()
    {
        _store.Apply(Everything());
        await using var claude = await Claude();
        async Task<string> Call(string tool, string json)
        {
            var r = await claude.CallToolAsync(tool, Args(json));
            Assert.True(r.IsError is not true, $"{tool}: {Text(r)}");
            return Text(r);
        }
        Assert.Contains("Curry", await Call("get_recipes", "{}"));
        Assert.Contains("Chicken", await Call("get_recipe", """{ "recipe": "curry" }"""));
        Assert.Contains("Toast", await Call("save_recipes", """{ "recipes": [{ "name": "Toast", "portions": 1, "ingredients": [{ "name": "Bread" }], "steps": [] }] }"""));
        Assert.Contains("Toast", await Call("archive_recipe", """{ "recipe": "Toast" }"""));
        Assert.DoesNotContain("Toast", await Call("get_recipes", "{}"));
        Assert.Contains("Rice", await Call("get_plan", """{ "from": "2030-01-01", "to": "2030-01-07" }"""));
        Assert.Contains("not cooked until", await Call("move_cooking", $$"""{ "id": "{{Session.Id}}", "to": "2030-01-03" }"""));
        Assert.Contains("Soup", await Call("save_cooking", """{ "cooking": { "date": "2030-01-05", "items": [{ "name": "Soup", "portions": 2 }] } }"""));
        Assert.Contains("Pizza", await Call("set_meal", """{ "meal": { "date": "2030-01-05", "slot": "Dinner", "parts": [{ "kind": "Text", "name": "Pizza" }] } }"""));
        Assert.Contains("is a shopping day", await Call("set_shopping_day", """{ "date": "2030-01-09", "shopping": true }"""));
        Assert.Contains("450 g", await Call("get_shopping_list", """{ "date": "2030-01-02" }"""));
        Assert.Contains("Dish soap", await Call("add_to_shopping_list", """{ "date": "2030-01-02", "items": ["Dish soap"] }"""));
        Assert.Contains("chicken", await Call("set_dont_buy", """{ "names": ["chicken"] }"""));
        Assert.DoesNotContain("450 g", await Call("get_shopping_list", """{ "date": "2030-01-02" }"""));
        Assert.DoesNotContain("chicken", await Call("set_dont_buy", """{ "names": ["Chicken"], "dontBuy": false }"""));
        Assert.Contains("450 g", await Call("get_shopping_list", """{ "date": "2030-01-02" }"""));
        Assert.Contains("Deleted", await Call("delete_cooking", $$"""{ "id": "{{Session.Id}}" }"""));
    }
}
