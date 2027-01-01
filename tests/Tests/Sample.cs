using MealPlanning.Core;

// One after another: some tests measure real time, and two servers could pick the same free port.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace MealPlanning.Tests;

/// <summary>A small plan: shop and cook on Wednesday, eat until Friday, shop again on Saturday.</summary>
static class Sample
{
    public static readonly DateOnly Wed = new(2030, 1, 2), Thu = Wed.AddDays(1), Fri = Wed.AddDays(2), Sat = Wed.AddDays(3), Tue = Wed.AddDays(-1);

    public static readonly Recipe Curry = new()
    {
        Id = Guid.NewGuid(), Name = "Curry", Portions = 3,
        Ingredients = [new("Onion", 1), new("Chicken", 450, "g"), new("Salt")],
    };
    public static readonly Recipe Wraps = new()
    {
        Id = Guid.NewGuid(), Name = "Wraps", Portions = 1, Ingredients = [new("Tortilla", 2), new("onion", 0.5m)],
    };

    public static readonly CookItem CurryItem = new() { Id = Guid.NewGuid(), RecipeId = Curry.Id, Name = "Curry", Portions = 3 };
    public static readonly CookItem RiceItem = new() { Id = Guid.NewGuid(), Name = "Rice", Portions = 3, AmountPerPortion = 60, Unit = "g" };
    public static readonly Cooking Session = new() { Id = Guid.NewGuid(), Date = Wed, ReadyBy = MealSlot.Dinner, Items = [CurryItem, RiceItem] };
    public static readonly ShoppingDay ShopWed = new(Guid.NewGuid(), Wed), ShopSat = new(Guid.NewGuid(), Sat);

    public static MealPart Eat(CookItem i) => new() { Kind = PartKind.Cooked, Name = i.Name, CookItemId = i.Id };
    public static Meal Meal(DateOnly date, MealSlot slot, params MealPart[] parts) => new() { Id = Guid.NewGuid(), Date = date, Slot = slot, Parts = parts };

    public static PlanState Plan() => new()
    {
        Revision = 1,
        Recipes = [Curry, Wraps],
        Cookings = [Session],
        ShoppingDays = [ShopWed, ShopSat],
        Meals =
        [
            Meal(Wed, MealSlot.Dinner, Eat(CurryItem), Eat(RiceItem)),
            Meal(Thu, MealSlot.Dinner, Eat(CurryItem), Eat(RiceItem)),
            Meal(Fri, MealSlot.Dinner, Eat(CurryItem), Eat(RiceItem)),
            Meal(Fri, MealSlot.Lunch, new MealPart { Kind = PartKind.Quick, Name = "Wraps", RecipeId = Wraps.Id }),
            Meal(Thu, MealSlot.Lunch, new MealPart { Kind = PartKind.Item, Name = "Bread", Amount = 80, Unit = "g" }, new MealPart { Kind = PartKind.Text, Name = "Eating out" }),
            Meal(Sat, MealSlot.Lunch, new MealPart { Kind = PartKind.Quick, Name = "Wraps", RecipeId = Wraps.Id }),
        ],
    };
}
