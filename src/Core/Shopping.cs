namespace MealPlanning.Core;

/// <param name="Amount">What to buy, in g, ml or the unit as written.</param>
/// <param name="Needed">The whole amount the plan needs. Differs from Amount when some of it is already ticked off.</param>
/// <param name="Why">What it is for.</param>
public sealed record ShoppingLine(string Key, string Name, decimal? Amount, decimal? Needed, string Unit, string Why, bool Checked, bool Manual);

public static class Shopping
{
    public const string ManualPrefix = "manual:";

    /// <summary>The day after the last day the list covers, or null if there is no later shopping day.</summary>
    public static DateOnly? NextShop(PlanState state, ShoppingDay day) =>
        state.ShoppingDays.Where(d => d.Date > day.Date).Select(d => (DateOnly?)d.Date).Min();

    public static IReadOnlyList<ShoppingLine> List(PlanState state, ShoppingDay day)
    {
        var until = NextShop(state, day) ?? DateOnly.MaxValue;
        bool Covers(DateOnly d) => d >= day.Date && d < until;

        var needs = new Dictionary<string, Need>();
        void Add(string name, decimal? amount, string unit, string why)
        {
            if (!state.IsBought(name)) return;
            var (factor, u) = Amounts.Base(unit);
            var key = Key(name, u);
            if (!needs.TryGetValue(key, out var need)) needs[key] = need = new(name.Trim(), u);
            if (amount is { } a) need.Amount = (need.Amount ?? 0) + a * factor;
            if (!need.Why.Contains(why)) need.Why.Add(why);
        }
        void AddRecipe(Recipe recipe, int portions, string why)
        {
            foreach (var i in recipe.Ingredients) Add(i.Name, i.Amount * portions / recipe.Portions, i.Unit, why);
        }

        foreach (var cooking in state.Cookings.Where(c => Covers(c.Date)).OrderBy(c => c.Date))
            foreach (var item in cooking.Items)
                if (state.Recipe(item.RecipeId) is { } recipe) AddRecipe(recipe, item.Portions, recipe.Name);
                else Add(item.Name, item.AmountPerPortion * item.Portions, item.Unit, $"{cooking.Date:ddd} cooking");

        foreach (var meal in state.Meals.Where(m => Covers(m.Date)).OrderBy(m => m.Date).ThenBy(m => m.Slot))
            foreach (var part in meal.Parts)
                if (part.Kind == PartKind.Quick && state.Recipe(part.RecipeId) is { } recipe) AddRecipe(recipe, part.Portions, recipe.Name);
                else if (part.Kind == PartKind.Item) Add(part.Name, part.Amount, part.Unit, $"{meal.Date:ddd} {meal.Slot.ToString().ToLowerInvariant()}");

        var marks = state.Marks.Where(m => m.ShoppingDayId == day.Id).ToDictionary(m => m.Key);
        var lines = new List<ShoppingLine>();
        foreach (var (key, need) in needs)
        {
            var mark = marks.GetValueOrDefault(key);
            if (mark is { Removed: true }) continue;
            var needed = mark?.AmountOverride ?? need.Amount;
            var isChecked = mark is { Checked: true };
            var amount = needed;
            var why = string.Join(", ", need.Why);
            if (isChecked && needed > (mark!.CheckedAmount ?? needed) + 0.01m)
            {
                // The plan needs more than was bought: show only the difference.
                isChecked = false;
                amount = needed - mark.CheckedAmount;
                why = "More than you ticked off. " + why;
            }
            lines.Add(new(key, need.Name, amount, needed, need.Unit, why, isChecked, false));
        }
        foreach (var mark in marks.Values.Where(m => m.ManualName is not null && !m.Removed).OrderBy(m => m.Key))
            lines.Add(new(mark.Key, mark.ManualName!, null, null, "", "Added by you", mark.Checked, true));
        return [.. lines.OrderBy(l => l.Manual).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)];
    }

    static ShoppingMark Current(PlanState state, ShoppingDay day, ShoppingLine line, DateTimeOffset now) =>
        (state.Marks.FirstOrDefault(m => m.ShoppingDayId == day.Id && m.Key == line.Key)
            ?? new ShoppingMark { ShoppingDayId = day.Id, Key = line.Key }) with { UpdatedAt = now };

    public static ShoppingMark Tick(PlanState state, ShoppingDay day, ShoppingLine line, bool on, DateTimeOffset now) =>
        Current(state, day, line, now) with { Checked = on, CheckedAmount = on ? line.Needed : null };

    public static ShoppingMark Remove(PlanState state, ShoppingDay day, ShoppingLine line, DateTimeOffset now) =>
        Current(state, day, line, now) with { Removed = true };

    public static ShoppingMark SetAmount(PlanState state, ShoppingDay day, ShoppingLine line, decimal amount, DateTimeOffset now) =>
        Current(state, day, line, now) with { AmountOverride = amount };

    public static ShoppingMark AddManual(ShoppingDay day, string name, DateTimeOffset now) =>
        new() { ShoppingDayId = day.Id, Key = ManualPrefix + Guid.CreateVersion7(now), ManualName = name.Trim(), UpdatedAt = now };

    static string Key(string name, string unit) => name.Trim().ToLowerInvariant() + "|" + unit;

    sealed class Need(string name, string unit)
    {
        public string Name { get; } = name;
        public string Unit { get; } = unit;
        public decimal? Amount { get; set; }
        public List<string> Why { get; } = [];
    }
}
