using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MealPlanning.Core;
using Microsoft.Data.Sqlite;

namespace MealPlanning.Server;

public sealed class StaleRevisionException() : Exception("The plan has changed in the meantime.");

/// <summary>
/// The main copy of the data. The whole plan is small, so it stays in memory;
/// every change is first written to SQLite in one transaction.
/// </summary>
public sealed class Store
{
    const string RevisionKey = "revision", AppTokenKey = "app-token", ClaudeTokenKey = "claude-token";
    static readonly TimeSpan PairingTime = TimeSpan.FromMinutes(10);
    const int PairingAttempts = 5;

    readonly string _connection;
    readonly Lock _lock = new();
    PlanState _state;

    public Store(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(dataDir, "plan.db") }.ToString();
        using var db = Open();
        Run(db, null, """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS item (kind TEXT NOT NULL, id TEXT NOT NULL, json TEXT NOT NULL, PRIMARY KEY (kind, id)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS setting (name TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS pairing (code TEXT PRIMARY KEY, expires INTEGER NOT NULL, attempts INTEGER NOT NULL) WITHOUT ROWID;
            """);
        AppToken = Secret(db, AppTokenKey);
        ClaudeToken = Secret(db, ClaudeTokenKey);
        _state = new PlanState
        {
            Revision = long.Parse(Setting(db, RevisionKey) ?? "0"),
            Recipes = Load(db, "recipe", CoreJson.Default.Recipe),
            Cookings = Load(db, "cooking", CoreJson.Default.Cooking),
            Meals = Load(db, "meal", CoreJson.Default.Meal),
            ShoppingDays = Load(db, "shopping-day", CoreJson.Default.ShoppingDay),
            Marks = Load(db, "mark", CoreJson.Default.ShoppingMark),
            DontBuy = Load(db, "dont-buy", CoreJson.Default.String),
            ShopItems = Load(db, "shop-item", CoreJson.Default.ShopItem),
            Home = Load(db, "home", CoreJson.Default.HomeItem),
        };
    }

    public string AppToken { get; }
    public string ClaudeToken { get; }

    public PlanState State { get { lock (_lock) return _state; } }

    public PlanState Apply(ChangeSet changes) => Apply(_ => changes);

    /// <summary>Builds the changes from the current state and saves them, with nothing able to change in between.</summary>
    public PlanState Apply(Func<PlanState, ChangeSet> build)
    {
        lock (_lock)
        {
            var changes = build(_state);
            if (changes.BaseRevision is { } based && based != _state.Revision) throw new StaleRevisionException();
            return Save(PlanChanges.Apply(_state, changes));
        }
    }

    public PlanState ApplyMarks(IReadOnlyList<ShoppingMark> marks)
    {
        lock (_lock)
        {
            var next = PlanChanges.ApplyMarks(_state, marks);
            return ReferenceEquals(next, _state) ? _state : Save(next);
        }
    }

    PlanState Save(PlanState next)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        Diff(db, tx, "recipe", _state.Recipes, next.Recipes, x => x.Id.ToString(), CoreJson.Default.Recipe);
        Diff(db, tx, "cooking", _state.Cookings, next.Cookings, x => x.Id.ToString(), CoreJson.Default.Cooking);
        Diff(db, tx, "meal", _state.Meals, next.Meals, x => x.Id.ToString(), CoreJson.Default.Meal);
        Diff(db, tx, "shopping-day", _state.ShoppingDays, next.ShoppingDays, x => x.Id.ToString(), CoreJson.Default.ShoppingDay);
        Diff(db, tx, "mark", _state.Marks, next.Marks, x => $"{x.ShoppingDayId}/{x.Key}", CoreJson.Default.ShoppingMark);
        Diff(db, tx, "dont-buy", _state.DontBuy, next.DontBuy, x => x.ToLowerInvariant(), CoreJson.Default.String);
        Diff(db, tx, "shop-item", _state.ShopItems, next.ShopItems, x => x.Name.ToLowerInvariant(), CoreJson.Default.ShopItem);
        Diff(db, tx, "home", _state.Home, next.Home, x => x.Name.ToLowerInvariant(), CoreJson.Default.HomeItem);
        SetSetting(db, tx, RevisionKey, next.Revision.ToString());
        tx.Commit();
        return _state = next;
    }

    static void Diff<T>(SqliteConnection db, SqliteTransaction tx, string kind, IReadOnlyList<T> old, IReadOnlyList<T> now, Func<T, string> id, JsonTypeInfo<T> type) where T : class
    {
        if (ReferenceEquals(old, now)) return;
        var before = old.ToDictionary(id);
        foreach (var x in now)
            if (!before.Remove(id(x), out var was) || !ReferenceEquals(was, x))
                Run(db, tx, "INSERT INTO item (kind, id, json) VALUES ($k, $i, $j) ON CONFLICT DO UPDATE SET json = $j",
                    ("$k", kind), ("$i", id(x)), ("$j", JsonSerializer.Serialize(x, type)));
        foreach (var gone in before.Keys) Run(db, tx, "DELETE FROM item WHERE kind = $k AND id = $i", ("$k", kind), ("$i", gone));
    }

    /// <summary>Makes a short code that a new device can trade for the app token, once.</summary>
    public string NewPairingCode(DateTimeOffset now)
    {
        // No letters or digits that are easily mistaken for each other.
        var code = RandomNumberGenerator.GetString("ABCDEFGHJKMNPQRSTUVWXYZ23456789", 8);
        using var db = Open();
        Run(db, null, "DELETE FROM pairing; INSERT INTO pairing VALUES ($c, $e, 0)", ("$c", code), ("$e", (now + PairingTime).ToUnixTimeSeconds()));
        return code;
    }

    /// <summary>Returns the app token if the code is right. Five wrong tries cancel the code.</summary>
    public string? Pair(string code, DateTimeOffset now)
    {
        lock (_lock)
        {
            using var db = Open();
            Run(db, null, "DELETE FROM pairing WHERE expires < $n OR attempts >= $a", ("$n", now.ToUnixTimeSeconds()), ("$a", PairingAttempts));
            var right = Scalar(db, "SELECT code FROM pairing") as string;
            var given = new string([.. code.Where(char.IsLetterOrDigit)]).ToUpperInvariant();
            if (right is null || !Same(right, given))
            {
                Run(db, null, "UPDATE pairing SET attempts = attempts + 1");
                return null;
            }
            Run(db, null, "DELETE FROM pairing");
            return AppToken;
        }
    }

    public static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        return db;
    }

    static List<T> Load<T>(SqliteConnection db, string kind, JsonTypeInfo<T> type)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT json FROM item WHERE kind = $k";
        cmd.Parameters.AddWithValue("$k", kind);
        using var reader = cmd.ExecuteReader();
        var result = new List<T>();
        while (reader.Read()) result.Add(JsonSerializer.Deserialize(reader.GetString(0), type)!);
        return result;
    }

    static string Secret(SqliteConnection db, string name)
    {
        Run(db, null, "INSERT INTO setting VALUES ($n, $v) ON CONFLICT DO NOTHING", ("$n", name), ("$v", RandomNumberGenerator.GetHexString(64, lowercase: true)));
        return Setting(db, name)!;
    }

    static string? Setting(SqliteConnection db, string name) => Scalar(db, "SELECT value FROM setting WHERE name = $n", ("$n", name)) as string;

    static void SetSetting(SqliteConnection db, SqliteTransaction? tx, string name, string value) =>
        Run(db, tx, "INSERT INTO setting VALUES ($n, $v) ON CONFLICT DO UPDATE SET value = $v", ("$n", name), ("$v", value));

    static object? Scalar(SqliteConnection db, string sql, params (string, object)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        return cmd.ExecuteScalar();
    }

    static void Run(SqliteConnection db, SqliteTransaction? tx, string sql, params (string, object)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        cmd.ExecuteNonQuery();
    }
}
