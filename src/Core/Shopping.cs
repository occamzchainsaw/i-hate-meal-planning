namespace MealPlanning.Core;

/// <param name="Amount">What to buy, in g, ml or the unit as written. Rounded up to what the shop sells, if that is known.</param>
/// <param name="Text">The same for reading, such as "2 × 400 g".</param>
/// <param name="Exact">What the plan really needs, for reading. Empty if that is what to buy.</param>
/// <param name="Bought">What is already ticked off, when the plan has come to need more than that.</param>
/// <param name="Why">What it is for.</param>
/// <param name="Mark">What the user did to this line so far.</param>
public sealed record ShoppingLine(string Key, string Name, decimal? Amount, string Unit, string Text, string Exact, decimal? Bought, string Why, bool Checked, bool Manual, ShoppingMark? Mark)
{
    public decimal? Total => Amount is null ? null : Amount + (Bought ?? 0);
}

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
            var written = Key(name, u);
            var shop = state.ShopItem(name);
            // In the shop's unit, so 2 apples and 300 g of apples become one line.
            var turned = amount is null ? 1 : shop?.Factor(u);
            if (shop is not null && turned is { } t) (factor, u) = (factor * t, shop.Unit);
            else shop = null;
            var key = Key(name, u);
            if (!needs.TryGetValue(key, out var need)) needs[key] = need = new(name.Trim(), u, shop);
            need.Written[written] = turned ?? 1;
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
            // A shop size can change the unit of a line that already has a tick or an edit.
            if (mark is null && need.Written.Count == 1 && need.Written.First() is var (written, turned) && marks.TryGetValue(written, out var old))
                mark = old with { Key = key, CheckedAmount = old.CheckedAmount * turned, AmountOverride = old.AmountOverride * turned };
            if (mark is { Removed: true }) continue;

            var needed = mark?.AmountOverride ?? need.Amount;
            decimal? bought = mark is { Checked: true } ? mark.CheckedAmount ?? needed : null;
            var isChecked = mark is { Checked: true } && !(needed > bought + 0.01m);
            var why = string.Join(", ", need.Why);
            if (bought is not null && !isChecked) why = "More than you ticked off. " + why;
            var amount = isChecked ? bought : needed - (bought ?? 0);
            var (text, exact) = (Amounts.Format(amount, need.Unit), "");
            if (amount is { } a && mark?.AmountOverride is null && need.Shop?.Packages(a) is { Count: > 0 } packages)
            {
                text = need.Shop.Describe(packages);
                var total = packages.Sum(p => p.Count * p.Size);
                if (Math.Abs(total - a) > a / 1000) exact = Amounts.Format(a, need.Unit);
                amount = total;
            }
            lines.Add(new(key, need.Name, amount, need.Unit, text, exact, isChecked ? null : bought, why, isChecked, false, mark));
        }
        foreach (var mark in marks.Values.Where(m => m.ManualName is not null && !m.Removed).OrderBy(m => m.Key))
            lines.Add(new(mark.Key, mark.ManualName!, null, "", "", "", null, "Added by you", mark.Checked, true, mark));
        return [.. lines.OrderBy(l => l.Manual).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)];
    }

    static ShoppingMark Current(PlanState state, ShoppingDay day, ShoppingLine line, DateTimeOffset now) =>
        (state.Marks.FirstOrDefault(m => m.ShoppingDayId == day.Id && m.Key == line.Key) ?? line.Mark
            ?? new ShoppingMark { ShoppingDayId = day.Id, Key = line.Key }) with { UpdatedAt = now };

    public static ShoppingMark Tick(PlanState state, ShoppingDay day, ShoppingLine line, bool on, DateTimeOffset now) =>
        Current(state, day, line, now) with { Checked = on, CheckedAmount = on ? line.Total : null };

    public static ShoppingMark Remove(PlanState state, ShoppingDay day, ShoppingLine line, DateTimeOffset now) =>
        Current(state, day, line, now) with { Removed = true };

    public static ShoppingMark SetAmount(PlanState state, ShoppingDay day, ShoppingLine line, decimal amount, DateTimeOffset now) =>
        Current(state, day, line, now) with { AmountOverride = amount };

    public static ShoppingMark AddManual(ShoppingDay day, string name, DateTimeOffset now) =>
        new() { ShoppingDayId = day.Id, Key = ManualPrefix + Guid.CreateVersion7(now), ManualName = name.Trim(), UpdatedAt = now };

    static string Key(string name, string unit) => name.Trim().ToLowerInvariant() + "|" + unit;

    sealed class Need(string name, string unit, ShopItem? shop)
    {
        public string Name { get; } = name;
        public string Unit { get; } = unit;
        public ShopItem? Shop { get; } = shop;
        /// <summary>The keys this line would have without a shop size, and how to turn their amounts into the shop's unit.</summary>
        public Dictionary<string, decimal> Written { get; } = [];
        public decimal? Amount { get; set; }
        public List<string> Why { get; } = [];
    }
}
