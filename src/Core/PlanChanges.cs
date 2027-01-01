namespace MealPlanning.Core;

public sealed class PlanException(string message) : Exception(message);

public static class PlanChanges
{
    /// <summary>Applies a change set, or throws <see cref="PlanException"/> and changes nothing.</summary>
    public static PlanState Apply(PlanState state, ChangeSet c)
    {
        var next = state with
        {
            Revision = state.Revision + 1,
            Recipes = Merge(state.Recipes, c.Recipes, [], r => r.Id),
            Cookings = Merge(state.Cookings, c.Cookings, c.DeleteCookings, x => x.Id),
            Meals = Merge(state.Meals, c.Meals, c.DeleteMeals, x => x.Id),
            ShoppingDays = Merge(state.ShoppingDays, c.ShoppingDays, c.DeleteShoppingDays, x => x.Id),
            Marks = c.DeleteShoppingDays.Count == 0
                ? state.Marks
                : [.. state.Marks.Where(m => !c.DeleteShoppingDays.Contains(m.ShoppingDayId))],
            DontBuy = c.DontBuy.Count + c.BuyAgain.Count == 0
                ? state.DontBuy
                : [.. state.DontBuy.Concat(c.DontBuy.Select(n => n.Trim())).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Except(c.BuyAgain.Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase)],
            ShopItems = c.ShopItems.Count + c.DeleteShopItems.Count == 0
                ? state.ShopItems
                : [.. state.ShopItems.Where(i => !c.ShopItems.Select(n => n.Name).Concat(c.DeleteShopItems).Any(n => n.Trim().Equals(i.Name, StringComparison.OrdinalIgnoreCase))),
                    .. c.ShopItems.Select(i => i.Tidy())],
            Home = c.Home.Count == 0
                ? state.Home
                : [.. state.Home.Where(i => !c.Home.Any(n => n.Name.Trim().Equals(i.Name, StringComparison.OrdinalIgnoreCase))), .. c.Home.Select(i => i with { Name = i.Name.Trim() })],
        };
        Validate(next, c);
        return next;
    }

    /// <summary>Keeps the newer version of each mark, so ticks made offline can be sent late or twice.</summary>
    public static PlanState ApplyMarks(PlanState state, IReadOnlyList<ShoppingMark> marks)
    {
        var all = state.Marks.ToDictionary(m => (m.ShoppingDayId, m.Key));
        var changed = false;
        foreach (var m in marks)
        {
            if (state.ShoppingDays.All(d => d.Id != m.ShoppingDayId)) continue;
            if (string.IsNullOrWhiteSpace(m.Key)) continue;
            if (all.TryGetValue((m.ShoppingDayId, m.Key), out var old) && old.UpdatedAt >= m.UpdatedAt) continue;
            all[(m.ShoppingDayId, m.Key)] = m;
            changed = true;
        }
        return changed ? state with { Revision = state.Revision + 1, Marks = [.. all.Values] } : state;
    }

    static List<T> Merge<T>(IReadOnlyList<T> old, IReadOnlyList<T> upserts, IReadOnlyList<Guid> deletes, Func<T, Guid> id)
    {
        var replaced = upserts.Select(id).ToHashSet();
        if (replaced.Count != upserts.Count) throw new PlanException("The same id appears twice in one change.");
        return [.. old.Where(x => !replaced.Contains(id(x)) && !deletes.Contains(id(x))), .. upserts];
    }

    static void Validate(PlanState next, ChangeSet c)
    {
        foreach (var r in c.Recipes)
        {
            Require(!string.IsNullOrWhiteSpace(r.Name), "A recipe needs a name.");
            Require(r.Portions is >= 1 and <= 100, $"{r.Name}: portions must be between 1 and 100.");
            Require(r.Ingredients.All(i => !string.IsNullOrWhiteSpace(i.Name)), $"{r.Name}: every ingredient needs a name.");
            Require(r.Ingredients.All(i => i.Amount is null or > 0), $"{r.Name}: ingredient amounts must be above zero.");
        }
        foreach (var k in c.Cookings)
            foreach (var i in k.Items)
            {
                Require(!string.IsNullOrWhiteSpace(i.Name), $"Cooking on {k.Date:yyyy-MM-dd}: every item needs a name.");
                Require(i.Portions is >= 1 and <= 100, $"{i.Name}: portions must be between 1 and 100.");
                Require(i.AmountPerPortion is null or > 0, $"{i.Name}: the amount must be above zero.");
                Require(i.RecipeId is null || next.Recipe(i.RecipeId) is not null, $"{i.Name}: that recipe does not exist.");
            }
        foreach (var m in c.Meals)
            foreach (var p in m.Parts)
            {
                var where = $"{m.Slot} on {m.Date:yyyy-MM-dd}";
                Require(!string.IsNullOrWhiteSpace(p.Name), $"{where}: every part needs a name.");
                Require(p.Portions is >= 1 and <= 100, $"{where}: portions must be between 1 and 100.");
                Require(p.Amount is null or > 0, $"{where}: amounts must be above zero.");
                Require(p.Kind != PartKind.Cooked || p.CookItemId is not null, $"{where}: {p.Name} is not linked to a cooking session.");
                Require(p.Kind != PartKind.Quick || next.Recipe(p.RecipeId) is not null, $"{where}: the recipe for {p.Name} does not exist.");
            }

        Require(c.DontBuy.All(n => !string.IsNullOrWhiteSpace(n)), "Something that is never bought needs a name.");

        foreach (var i in c.ShopItems)
        {
            Require(!string.IsNullOrWhiteSpace(i.Name), "A shop size needs the name of an ingredient.");
            Require(i.Sizes.All(s => s > 0), $"{i.Name}: sizes must be above zero.");
            Require(i.Sizes.Count <= 6, $"{i.Name}: give at most six sizes.");
            Require(i.Measures.All(m => m.Amount > 0), $"{i.Name}: a measure must be above zero.");
        }
        Require(c.ShopItems.Select(i => i.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == c.ShopItems.Count, "The same ingredient has two shop sizes in one change.");

        foreach (var i in c.Home)
        {
            Require(!string.IsNullOrWhiteSpace(i.Name), "Something you have at home needs a name.");
            Require(i.Amounts.All(a => a.Amount is null or > 0), $"{i.Name}: the amount must be above zero.");
        }
        Require(c.Home.Select(i => i.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == c.Home.Count, "The same ingredient is counted twice in one change.");

        var items = next.Cookings.SelectMany(k => k.Items).Select(i => i.Id).ToList();
        Require(items.Distinct().Count() == items.Count, "Two cooked items have the same id.");
        var meal = next.Meals.GroupBy(m => (m.Date, m.Slot)).FirstOrDefault(g => g.Count() > 1);
        Require(meal is null, $"There is already a {meal?.Key.Slot} on {meal?.Key.Date:yyyy-MM-dd}.");
        var shop = next.ShoppingDays.GroupBy(d => d.Date).FirstOrDefault(g => g.Count() > 1);
        Require(shop is null, $"{shop?.Key:yyyy-MM-dd} is already a shopping day.");
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new PlanException(message);
    }
}
