namespace MealPlanning.Core;

/// <summary>How much of another unit one unit is, such as 1 tbsp = 15 g. An empty unit is one piece.</summary>
public sealed record Measure
{
    public string Unit { get; set; } = "";
    public decimal Amount { get; init; }
    public string In { get; set; } = "";
}

/// <summary>How an ingredient is sold. Goes for every ingredient with that name.</summary>
public sealed record ShopItem
{
    public required string Name { get; init; }
    /// <summary>What the shop measures it in: g, ml, something like bunch, or empty for things that are counted.</summary>
    public string Unit { get; set; } = "";
    /// <summary>The package sizes in that unit, just 1 for single pieces. Empty if any amount can be bought.</summary>
    public IReadOnlyList<decimal> Sizes { get; set; } = [];
    /// <summary>For recipes that use another unit than the shop.</summary>
    public IReadOnlyList<Measure> Measures { get; set; } = [];
    /// <summary>Set by the user in the app, so Claude leaves it alone.</summary>
    public bool ByHand { get; init; }

    static readonly Measure[] Spoons = [new() { Unit = "tbsp", Amount = 15, In = "ml" }, new() { Unit = "tsp", Amount = 5, In = "ml" }];

    /// <summary>The same with kg as g, l as ml and the sizes in order.</summary>
    internal ShopItem Tidy()
    {
        var (factor, unit) = Amounts.Base(Unit);
        return this with
        {
            Name = Name.Trim(), Unit = unit, Sizes = [.. Sizes.Select(s => s * factor).Distinct().Order()],
            Measures = [.. Measures.Select(m => m with { Unit = m.Unit.Trim(), In = m.In.Trim() })],
        };
    }

    /// <summary>How much of the shop's unit one of this unit is, or null if that is not known.</summary>
    public decimal? Factor(string unit)
    {
        // Follows the measures from one unit to the next: a tbsp is 15 ml, and a ml of this may be 1.1 g.
        var known = new Dictionary<string, decimal>();
        var next = new Queue<string>();
        void Reach(string u, decimal factor) { if (known.TryAdd(u, factor)) next.Enqueue(u); }
        var (first, from) = Plain(unit);
        var (_, to) = Plain(Unit);
        Reach(from, first);
        while (next.TryDequeue(out var u))
        {
            if (u == to) return known[u];
            foreach (var m in Measures.Concat(Spoons).Where(m => m.Amount > 0))
            {
                var (a, left) = Plain(m.Unit);
                var (b, right) = Plain(m.In);
                var one = m.Amount * b / a;
                if (left == u) Reach(right, known[u] * one);
                if (right == u) Reach(left, known[u] / one);
            }
        }
        return null;
    }

    /// <summary>Slice and slices are the same unit.</summary>
    static (decimal Factor, string Unit) Plain(string unit)
    {
        var (factor, u) = Amounts.Base(unit);
        return (factor, u.Length > 2 && u.EndsWith('s') ? u[..^1] : u);
    }

    /// <summary>The packages to buy for an amount: as little too much as possible, without a heap of small packages where one larger will do.</summary>
    public IReadOnlyList<(int Count, decimal Size)> Packages(decimal need)
    {
        if (Sizes.Count == 0 || need <= 0) return [];
        decimal[] sizes = [.. Sizes.OrderDescending()];
        // One package more has to save at least a quarter of the smallest size.
        var each = sizes[^1] / 4;
        need *= 0.999m; // 1 kg is enough for ⅓ of 3 kg.
        int[] now = new int[sizes.Length], best = [];
        var least = decimal.MaxValue;

        void Try(int i, decimal left, decimal cost)
        {
            if (cost >= least) return;
            var enough = left <= 0 ? 0 : (int)Math.Min(1_000_000, Math.Ceiling(left / sizes[i]));
            var last = i == sizes.Length - 1;
            var (from, to) = last ? (enough, enough) : i == 0 ? (Math.Max(0, enough - 2), enough) : (0, Math.Min(20, enough));
            for (var n = to; n >= from; n--)
            {
                now[i] = n;
                var total = cost + n * (sizes[i] + each);
                if (!last) Try(i + 1, left - n * sizes[i], total);
                else if (total < least) (least, best) = (total, [.. now]);
            }
        }
        Try(0, need, 0);
        return [.. best.Select((n, i) => (n, sizes[i])).Where(p => p.n > 0)];
    }

    /// <summary>Such as "1 l", "2 × 400 g" or "4".</summary>
    public string Describe(IEnumerable<(int Count, decimal Size)> packages) => string.Join(" + ", packages.Select(p =>
        p.Size == 1 && Unit is not ("g" or "ml") ? Amounts.Format(p.Count, Unit) : (p.Count == 1 ? "" : $"{p.Count} × ") + Amounts.Format(p.Size, Unit)));
}

/// <summary>An ingredient by name, wherever it is used.</summary>
/// <param name="Units">The units it is written in.</param>
/// <param name="Unclear">The units that cannot be turned into what the shop sells. All of them if nothing is known about the shop.</param>
public sealed record IngredientUse(string Name, IReadOnlyList<string> Units, IReadOnlyList<string> Unclear, ShopItem? Shop, bool DontBuy)
{
    public bool IsClear => DontBuy || Shop is not null && Unclear.Count == 0;
}

public static class Ingredients
{
    /// <summary>Everything the recipes and the plan use. With dates, only what is cooked or eaten then.</summary>
    public static IReadOnlyList<IngredientUse> Used(PlanState state, DateOnly? from = null, DateOnly? to = null)
    {
        bool In(DateOnly d) => (from is null || d >= from) && (to is null || d <= to);
        var cooked = state.Cookings.Where(c => In(c.Date)).SelectMany(c => c.Items).ToList();
        var eaten = state.Meals.Where(m => In(m.Date)).SelectMany(m => m.Parts).ToList();
        var recipes = from is null && to is null
            ? state.Recipes.Where(r => !r.Archived)
            : cooked.Select(i => i.RecipeId).Concat(eaten.Where(p => p.Kind == PartKind.Quick).Select(p => p.RecipeId)).Distinct().Select(state.Recipe).OfType<Recipe>();
        List<Ingredient> used = [.. recipes.SelectMany(r => r.Ingredients)
            .Concat(cooked.Where(i => i.RecipeId is null).Select(i => new Ingredient(i.Name, i.AmountPerPortion, i.Unit)))
            .Concat(eaten.Where(p => p.Kind == PartKind.Item).Select(p => new Ingredient(p.Name, p.Amount, p.Unit)))];
        // What is at home can only be taken off if its unit fits too.
        var names = used.Select(i => i.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Of(state, used.Concat(state.Home.Where(h => names.Contains(h.Name)).SelectMany(h => h.Amounts.Select(a => new Ingredient(h.Name, a.Amount, a.Unit)))));
    }

    public static IReadOnlyList<IngredientUse> Of(PlanState state, IEnumerable<Ingredient> ingredients) =>
        [.. ingredients.GroupBy(i => i.Name.Trim(), StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var shop = state.ShopItem(g.Key);
            List<string> units = [.. g.Where(i => i.Amount is not null).Select(i => Amounts.Base(i.Unit).Unit).Distinct()];
            return new IngredientUse(g.Key, units, [.. units.Where(u => shop?.Factor(u) is null)], shop, !state.IsBought(g.Key));
        })];
}
