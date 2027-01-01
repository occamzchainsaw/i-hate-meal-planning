using System.Text.Json.Serialization;

namespace MealPlanning.Core;

/// <summary>Meals of a day, in the order they are eaten.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MealSlot>))]
public enum MealSlot { Breakfast, Lunch, Dinner, Snack }

public sealed record Ingredient(string Name, decimal? Amount = null, string Unit = "");

public sealed record Recipe
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    /// <summary>How many portions the ingredient amounts make.</summary>
    public int Portions { get; set; } = 1;
    public int? Minutes { get; init; }
    public int? KcalPerPortion { get; init; }
    public IReadOnlyList<Ingredient> Ingredients { get; set; } = [];
    public IReadOnlyList<string> Steps { get; set; } = [];
    public string Notes { get; set; } = "";
    /// <summary>Removed from the recipe list, but still readable from plans that use it.</summary>
    public bool Archived { get; init; }
}

/// <summary>Something cooked in a session: a stored recipe, or a plain item such as rice.</summary>
public sealed record CookItem
{
    public required Guid Id { get; init; }
    public Guid? RecipeId { get; init; }
    public required string Name { get; init; }
    public int Portions { get; set; } = 1;
    /// <summary>For plain items only: what one portion takes, for the shopping list.</summary>
    public decimal? AmountPerPortion { get; init; }
    public string Unit { get; set; } = "";
}

public sealed record Cooking
{
    public required Guid Id { get; init; }
    public required DateOnly Date { get; init; }
    /// <summary>The first meal of that day the food is ready for.</summary>
    public MealSlot ReadyBy { get; set; } = MealSlot.Dinner;
    public int? Minutes { get; init; }
    public IReadOnlyList<CookItem> Items { get; set; } = [];
}

[JsonConverter(typeof(JsonStringEnumConverter<PartKind>))]
public enum PartKind
{
    /// <summary>A portion from a cooking session.</summary>
    Cooked,
    /// <summary>A recipe made when it is eaten.</summary>
    Quick,
    /// <summary>An item with an amount, such as 80 g of bread.</summary>
    Item,
    /// <summary>Free text. Never on the shopping list.</summary>
    Text,
}

public sealed record MealPart
{
    public required PartKind Kind { get; init; }
    /// <summary>Kept even for cooked parts, so the meal still reads right if its cooking is deleted.</summary>
    public required string Name { get; init; }
    public Guid? CookItemId { get; init; }
    public Guid? RecipeId { get; init; }
    public int Portions { get; set; } = 1;
    public decimal? Amount { get; init; }
    public string Unit { get; set; } = "";
}

public sealed record Meal
{
    public required Guid Id { get; init; }
    public required DateOnly Date { get; init; }
    public required MealSlot Slot { get; init; }
    public IReadOnlyList<MealPart> Parts { get; set; } = [];
}

public sealed record ShoppingDay(Guid Id, DateOnly Date);

/// <summary>What the user did to one line of a shopping list. The lines themselves are computed from the plan.</summary>
public sealed record ShoppingMark
{
    public required Guid ShoppingDayId { get; init; }
    public required string Key { get; init; }
    public bool Checked { get; init; }
    /// <summary>The amount that was bought when it was ticked, so a later need for more shows up again.</summary>
    public decimal? CheckedAmount { get; init; }
    public decimal? AmountOverride { get; init; }
    public bool Removed { get; init; }
    /// <summary>Set for lines the user added by hand.</summary>
    public string? ManualName { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
    /// <summary>Every time something was ticked off, in the unit of the key. Empty for ticks from before version 0.6.0.</summary>
    public IReadOnlyList<Purchase> Purchases { get; set; } = [];

    [JsonIgnore]
    public IReadOnlyList<Purchase> Bought => !Checked ? [] : Purchases.Count > 0 ? Purchases : [new(UpdatedAt, CheckedAmount)];
}

public sealed record PlanState
{
    public long Revision { get; init; }
    public IReadOnlyList<Recipe> Recipes { get; set; } = [];
    public IReadOnlyList<Cooking> Cookings { get; set; } = [];
    public IReadOnlyList<Meal> Meals { get; set; } = [];
    public IReadOnlyList<ShoppingDay> ShoppingDays { get; set; } = [];
    public IReadOnlyList<ShoppingMark> Marks { get; set; } = [];
    /// <summary>Names of ingredients that are never bought, such as water. They stay in the recipes.</summary>
    public IReadOnlyList<string> DontBuy { get; set; } = [];

    public IReadOnlyList<ShopItem> ShopItems { get; set; } = [];

    /// <summary>The last count of each ingredient at home. See <see cref="Core.Home"/> for what is there now.</summary>
    public IReadOnlyList<HomeItem> Home { get; set; } = [];

    public HomeItem? HomeItem(string name) => Home.FirstOrDefault(i => i.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public ShopItem? ShopItem(string name) => ShopItems.FirstOrDefault(i => i.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    public bool IsBought(string name) => !DontBuy.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase);

    public Recipe? Recipe(Guid? id) => id is null ? null : Recipes.FirstOrDefault(r => r.Id == id);
}

/// <summary>A set of changes that is saved completely or not at all.</summary>
public sealed record ChangeSet
{
    /// <summary>The revision the changes were made on. The server refuses them if the plan has changed since.</summary>
    public long? BaseRevision { get; init; }
    public IReadOnlyList<Recipe> Recipes { get; set; } = [];
    public IReadOnlyList<Cooking> Cookings { get; set; } = [];
    public IReadOnlyList<Meal> Meals { get; set; } = [];
    public IReadOnlyList<ShoppingDay> ShoppingDays { get; set; } = [];
    public IReadOnlyList<Guid> DeleteCookings { get; set; } = [];
    public IReadOnlyList<Guid> DeleteMeals { get; set; } = [];
    public IReadOnlyList<Guid> DeleteShoppingDays { get; set; } = [];
    public IReadOnlyList<string> DontBuy { get; set; } = [];
    public IReadOnlyList<string> BuyAgain { get; set; } = [];
    /// <summary>Each replaces the one with the same name.</summary>
    public IReadOnlyList<ShopItem> ShopItems { get; set; } = [];
    public IReadOnlyList<string> DeleteShopItems { get; set; } = [];
    /// <summary>New counts. Each replaces the one with the same name.</summary>
    public IReadOnlyList<HomeItem> Home { get; set; } = [];
}

public sealed record ServerInfo(string Version, int ApiVersion);
public sealed record PairRequest(string Code);
public sealed record PairResponse(string Token);
public sealed record ErrorResponse(string Error);

public static class Api
{
    /// <summary>Raised when an older app or server can no longer talk to the other.</summary>
    public const int Version = 4;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PlanState))]
[JsonSerializable(typeof(ChangeSet))]
[JsonSerializable(typeof(List<ShoppingMark>))]
[JsonSerializable(typeof(ServerInfo))]
[JsonSerializable(typeof(PairRequest))]
[JsonSerializable(typeof(PairResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(string))]
public sealed partial class CoreJson : JsonSerializerContext;
