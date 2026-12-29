using System.Globalization;
using MealPlanning.Core;
using MealPlanning.Server;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;

var dataDir = Environment.GetEnvironmentVariable("DATA_DIR") ?? "data";
switch (args.FirstOrDefault())
{
    case "pair":
        var code = new Store(dataDir).NewPairingCode(DateTimeOffset.UtcNow);
        Console.WriteLine($"Type this code into the app: {code[..4]}-{code[4..]}");
        Console.WriteLine("It works once, for 10 minutes.");
        return;
    case "claude-token":
        Console.WriteLine(new Store(dataDir).ClaudeToken);
        return;
}

PlanServer.Build(args, new Store(dataDir)).Run();

namespace MealPlanning.Server
{
    public static class PlanServer
    {
        /// <summary>For the app. Keep it on your private network.</summary>
        public const int AppPort = 8080;
        /// <summary>For Claude. The only port that may be public: it answers nothing but /mcp, and only with the token.</summary>
        public const int ClaudePort = 8081;

        public static WebApplication Build(string[] args, Store store, int appPort = AppPort, int claudePort = ClaudePort)
        {
            var builder = WebApplication.CreateSlimBuilder(args);
            builder.WebHost.ConfigureKestrel(k => { k.ListenAnyIP(appPort); k.ListenAnyIP(claudePort); });
            builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning).AddFilter("ModelContextProtocol", LogLevel.Warning);
            builder.Services.AddSingleton(store);
            builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, CoreJson.Default));
            builder.Services.AddMcpServer(o => o.ServerInstructions = McpTools.Instructions).WithHttpTransport().WithTools<McpTools>();
            var app = builder.Build();

            app.Use(async (http, next) =>
            {
                var claude = http.Connection.LocalPort == claudePort;
                var mcp = http.Request.Path.StartsWithSegments("/mcp");
                if (claude != mcp)
                {
                    // Give strangers on the public port the same answer whatever they try.
                    http.Response.StatusCode = claude ? 401 : 404;
                    return;
                }
                var open = http.Request.Path == "/api/pair" || http.Request.Path == "/api/info";
                if (!open && !HasToken(http, claude ? store.ClaudeToken : store.AppToken))
                {
                    http.Response.StatusCode = 401;
                    return;
                }
                await next();
            });

            app.MapGet("/api/info", () => new ServerInfo(typeof(PlanServer).Assembly.GetName().Version!.ToString(3), Api.Version));
            app.MapPost("/api/pair", (PairRequest r) =>
                store.Pair(r.Code, DateTimeOffset.UtcNow) is { } token ? Results.Ok(new PairResponse(token)) : Results.Json(new ErrorResponse("That code is wrong or has expired."), CoreJson.Default.ErrorResponse, statusCode: 403));
            app.MapGet("/api/plan", (long? have) => store.State is var s && s.Revision == have ? Results.NoContent() : Results.Ok(s));
            app.MapPost("/api/changes", (ChangeSet changes) =>
            {
                try { return Results.Ok(store.Apply(changes)); }
                catch (StaleRevisionException e) { return Results.Json(new ErrorResponse(e.Message), CoreJson.Default.ErrorResponse, statusCode: 409); }
                catch (PlanException e) { return Results.Json(new ErrorResponse(e.Message), CoreJson.Default.ErrorResponse, statusCode: 400); }
            });
            app.MapPost("/api/marks", (List<ShoppingMark> marks) => store.ApplyMarks(marks));
            app.MapMcp("/mcp");
            return app;
        }

        static bool HasToken(HttpContext http, string token)
        {
            var header = http.Request.Headers.Authorization.ToString();
            return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && Store.Same(header["Bearer ".Length..].Trim(), token);
        }
    }
}
