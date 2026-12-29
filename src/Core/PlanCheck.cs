namespace MealPlanning.Core;

public enum ProblemKind
{
    /// <summary>The meal is eaten before the food is cooked.</summary>
    NotCookedYet,
    /// <summary>More meals use the food than there are portions.</summary>
    NoPortionLeft,
    /// <summary>The cooking session the meal relied on is gone.</summary>
    CookingGone,
    /// <summary>Portions are cooked but no meal uses them.</summary>
    Unassigned,
}

public sealed record Problem(ProblemKind Kind, DateOnly Date, string Text, Guid? MealId = null, MealSlot? Slot = null, Guid? CookItemId = null, int Portions = 0)
{
    public bool MealHasNoFood => Kind != ProblemKind.Unassigned;
}

public sealed record MealUse(Meal Meal, MealPart Part);

/// <summary>What stops working if a cooking session moves.</summary>
public sealed record MoveImpact(IReadOnlyList<Problem> Meals, DateOnly? ShoppingAfterCooking);

public static class PlanCheck
{
    /// <summary>The meals that eat a cooked item, in the order they are eaten.</summary>
    public static IReadOnlyList<MealUse> UsesOf(PlanState state, Guid cookItemId) =>
        [.. from m in state.Meals
            from p in m.Parts
            where p.Kind == PartKind.Cooked && p.CookItemId == cookItemId
            orderby m.Date, m.Slot
            select new MealUse(m, p)];

    /// <summary>Portions cooked minus portions used. Negative when too many meals use it.</summary>
    public static int Unassigned(PlanState state, CookItem item) =>
        item.Portions - UsesOf(state, item.Id).Sum(u => u.Part.Portions);

    public static bool IsReady(Cooking cooking, DateOnly date, MealSlot slot) =>
        date > cooking.Date || (date == cooking.Date && slot >= cooking.ReadyBy);

    public static IReadOnlyList<Problem> Problems(PlanState state)
    {
        var result = new List<Problem>();
        var known = new HashSet<Guid>();
        foreach (var cooking in state.Cookings)
            foreach (var item in cooking.Items)
            {
                known.Add(item.Id);
                var used = 0;
                foreach (var (meal, part) in UsesOf(state, item.Id))
                {
                    used += part.Portions;
                    if (!IsReady(cooking, meal.Date, meal.Slot))
                        result.Add(new(ProblemKind.NotCookedYet, meal.Date, $"{part.Name} is not cooked until {cooking.Date:ddd d MMM}", meal.Id, meal.Slot, item.Id));
                    else if (used > item.Portions)
                        result.Add(new(ProblemKind.NoPortionLeft, meal.Date, $"No portion of {part.Name} left", meal.Id, meal.Slot, item.Id));
                }
                if (used < item.Portions)
                    result.Add(new(ProblemKind.Unassigned, cooking.Date, $"{item.Name}: {Portions(item.Portions - used)} without a meal", CookItemId: item.Id, Portions: item.Portions - used));
            }
        foreach (var meal in state.Meals)
            foreach (var part in meal.Parts)
                if (part.Kind == PartKind.Cooked && !known.Contains(part.CookItemId!.Value))
                    result.Add(new(ProblemKind.CookingGone, meal.Date, $"{part.Name} is no longer being cooked", meal.Id, meal.Slot, part.CookItemId));
        return [.. result.OrderBy(p => p.Date).ThenBy(p => p.Slot)];
    }

    public static MoveImpact Move(PlanState state, Guid cookingId, DateOnly to)
    {
        var cooking = state.Cookings.First(c => c.Id == cookingId);
        var before = Problems(state).Where(p => p.MealHasNoFood).Select(p => (p.MealId, p.CookItemId)).ToHashSet();
        var moved = state with { Cookings = [.. state.Cookings.Select(c => c.Id == cookingId ? c with { Date = to } : c)] };
        var broken = Problems(moved).Where(p => p.MealHasNoFood && !before.Contains((p.MealId, p.CookItemId))).ToList();
        // The food was going to be bought on the last shopping day before the old date.
        DateOnly? shop = state.ShoppingDays.Where(d => d.Date <= cooking.Date).Select(d => (DateOnly?)d.Date).Max();
        return new(broken, shop > to ? shop : null);
    }

    static string Portions(int n) => n == 1 ? "1 portion" : $"{n} portions";
}
