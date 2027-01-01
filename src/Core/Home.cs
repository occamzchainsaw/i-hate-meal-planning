namespace MealPlanning.Core;

/// <param name="Amount">Null if there is some, but not known how much, as with salt.</param>
public sealed record HomeAmount(decimal? Amount = null, string Unit = "");

/// <summary>What the user said they have of one ingredient. What they have later is worked out from it.</summary>
public sealed record HomeItem
{
    public required string Name { get; init; }
    /// <summary>More than one only for units that cannot be added up. Empty if there is none left.</summary>
    public IReadOnlyList<HomeAmount> Amounts { get; set; } = [];
    /// <summary>In the user's own time, because meals have no time zone.</summary>
    public DateTimeOffset At { get; init; }
    /// <summary>The oldest of it has been there since then.</summary>
    public DateOnly Since { get; init; }
}

/// <summary>Something ticked off on a shopping list.</summary>
public sealed record Purchase(DateTimeOffset At, decimal? Amount = null);

/// <summary>An estimate of what is there.</summary>
public sealed record HomeStock(string Name, IReadOnlyList<HomeAmount> Amounts, DateOnly Since)
{
    public string Text => Home.Describe(Amounts);
}

/// <summary>Something the plan uses.</summary>
/// <param name="When">From then on it counts as used.</param>
public sealed record Use(string Name, decimal? Amount, string Unit, DateOnly Date, DateTime When, string Why);

/// <summary>
/// Works out what is at home: the last count, plus what was ticked off since, minus what the plan has used since.
/// Nothing of it is stored, so changing the plan or a tick later corrects it.
/// </summary>
public sealed class Home
{
    public const string Some = "Have it";

    readonly PlanState _state;
    readonly ILookup<string, Use> _uses;
    readonly ILookup<string, Bought> _bought;
    readonly Dictionary<(string, string), (decimal Factor, string Unit)> _units = [];

    sealed record Bought(string Name, string Unit, ShoppingDay Day, Purchase Purchase);

    public Home(PlanState state)
    {
        _state = state;
        _uses = Uses(state).ToLookup(u => Lower(u.Name));
        _bought = AllBought().ToLookup(b => b.Name);
    }

    static string Lower(string name) => name.Trim().ToLowerInvariant();

    public static string Describe(IEnumerable<HomeAmount> amounts) =>
        string.Join(" + ", amounts.Select(a => a.Amount is null ? Some : Amounts.Format(a.Amount, a.Unit)));

    /// <summary>The time where the user is. A server usually runs on another clock, so it goes by what the app sent last.</summary>
    public static DateTimeOffset Now(PlanState state)
    {
        DateTimeOffset? last = state.Marks.Select(m => m.UpdatedAt).Concat(state.Home.Select(h => h.At)).Select(t => (DateTimeOffset?)t).Max();
        return last is { } l ? DateTimeOffset.UtcNow.ToOffset(l.Offset) : DateTimeOffset.Now;
    }

    /// <summary>Everything the plan uses, except what is never bought.</summary>
    public static IEnumerable<Use> Uses(PlanState state)
    {
        IEnumerable<Use> Of(Recipe r, int portions, DateOnly date, MealSlot slot) =>
            r.Ingredients.Select(i => new Use(i.Name, i.Amount * portions / r.Portions, i.Unit, date, Done(date, slot), r.Name));

        var cooked = state.Cookings.OrderBy(c => c.Date).SelectMany(c => c.Items.SelectMany(i => state.Recipe(i.RecipeId) is { } r
            ? Of(r, i.Portions, c.Date, c.ReadyBy)
            : [new Use(i.Name, i.AmountPerPortion * i.Portions, i.Unit, c.Date, Done(c.Date, c.ReadyBy), $"{c.Date:ddd} cooking")]));
        var eaten = state.Meals.OrderBy(m => m.Date).ThenBy(m => m.Slot).SelectMany(m => m.Parts.SelectMany(p => p.Kind switch
        {
            PartKind.Quick when state.Recipe(p.RecipeId) is { } r => Of(r, p.Portions, m.Date, m.Slot),
            PartKind.Item => [new Use(p.Name, p.Amount, p.Unit, m.Date, Done(m.Date, m.Slot), $"{m.Date:ddd} {m.Slot.ToString().ToLowerInvariant()}")],
            _ => Enumerable.Empty<Use>(),
        }));
        return cooked.Concat(eaten).Where(u => state.IsBought(u.Name));
    }

    /// <summary>
    /// When a meal is surely over. Late on purpose: if somebody counts after an early dinner, the dinner is taken off twice
    /// and they buy a little too much. The other way round something would be missing.
    /// </summary>
    static DateTime Done(DateOnly date, MealSlot slot) => date.ToDateTime(new(slot switch { MealSlot.Breakfast => 10, MealSlot.Lunch => 14, MealSlot.Dinner => 20, _ => 22 }, 0));

    /// <summary>The unit amounts of this are kept in: the shop's if that is known, otherwise the one it is written in.</summary>
    (decimal Factor, string Unit) In(string name, string unit)
    {
        if (_units.TryGetValue((name, unit), out var known)) return known;
        var (factor, u) = Amounts.Base(unit);
        var shop = _state.ShopItem(name);
        return _units[(name, unit)] = shop?.Factor(u) is { } turned ? (factor * turned, shop.Unit) : (factor, u);
    }

    IEnumerable<Bought> AllBought()
    {
        var days = _state.ShoppingDays.ToDictionary(d => d.Id);
        return _state.Marks.Where(m => m.ManualName is null && m.Key.Contains('|') && days.ContainsKey(m.ShoppingDayId))
            .Select(m => (Mark: m, Name: m.Key[..m.Key.LastIndexOf('|')], Unit: m.Key[(m.Key.LastIndexOf('|') + 1)..]))
            .Select(m => (m.Mark, m.Name, m.Unit, In: In(m.Name, m.Unit)))
            // After a new shop size a line goes on under another unit. What it was before no longer counts.
            .GroupBy(m => (m.Mark.ShoppingDayId, m.Name, m.In.Unit))
            .SelectMany(g => g.Any(m => m.Unit == g.Key.Unit) ? g.Where(m => m.Unit == g.Key.Unit) : g)
            .Where(m => !m.Mark.Removed)
            .SelectMany(m => m.Mark.Bought.Select(p => new Bought(m.Name, m.In.Unit, days[m.Mark.ShoppingDayId], p with { Amount = p.Amount * m.In.Factor })));
    }

    /// <summary>What is there at a point in time. Later than now, it is what the plan leaves, without shopping that is still to do.</summary>
    public IReadOnlyList<HomeStock> At(DateTime time)
    {
        var counted = _state.Home.ToDictionary(h => Lower(h.Name), h => h.Name);
        var stock = new List<HomeStock>();
        foreach (var name in counted.Keys.Concat(_bought.Select(b => b.Key)).Distinct().Where(_state.IsBought))
        {
            var shelf = Run(name, time, null, null);
            if (shelf.IsEmpty) continue;
            var shown = counted.GetValueOrDefault(name) ?? _uses[name].FirstOrDefault()?.Name.Trim() ?? char.ToUpperInvariant(name[0]) + name[1..];
            stock.Add(new(shown, shelf.Amounts, shelf.Since ?? DateOnly.FromDateTime(time)));
        }
        return [.. stock.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>A new count. It replaces everything that was worked out before.</summary>
    public static HomeItem Count(PlanState state, string name, IReadOnlyList<HomeAmount> amounts, DateTimeOffset now)
    {
        var before = new Home(state).At(now.DateTime).FirstOrDefault(s => s.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
        return new() { Name = name.Trim(), Amounts = amounts, At = now, Since = before?.Since ?? DateOnly.FromDateTime(now.DateTime) };
    }

    /// <summary>What a shopping list has to add, by unit. Things ticked off on that list are left out, and given by <see cref="BoughtFor"/>.</summary>
    internal Dictionary<string, Cover> Covers(string name, ShoppingDay list, DateOnly? next)
    {
        var covers = new Dictionary<string, Cover>();
        Run(Lower(name), next?.ToDateTime(default) ?? DateTime.MaxValue, list, covers);
        return covers;
    }

    /// <summary>What was ticked off on a list after the last count. Anything before it is part of the count.</summary>
    internal IEnumerable<decimal?> BoughtFor(string name, string unit, ShoppingDay list)
    {
        var count = _state.HomeItem(name);
        return _bought[Lower(name)].Where(b => b.Day.Id == list.Id && b.Unit == unit && (count is null || b.Purchase.At > count.At)).Select(b => b.Purchase.Amount);
    }

    internal sealed class Cover
    {
        public decimal Need, Lack;
        /// <summary>True if something is used without an amount and there is none of it.</summary>
        public bool LacksSome;
        public required IReadOnlyList<HomeAmount> Have;
    }

    sealed class Shelf
    {
        public readonly Dictionary<string, decimal> Units = [];
        public bool Some;
        public DateOnly? Since;

        public bool IsEmpty => !Some && Units.Count == 0;
        public IReadOnlyList<HomeAmount> Amounts => Some ? [new()] : [.. Units.Select(u => new HomeAmount(u.Value, u.Key))];

        public void Add(decimal? amount, string unit, DateOnly date)
        {
            if (IsEmpty) Since = date;
            if (amount is { } a) Units[unit] = Units.GetValueOrDefault(unit) + a;
            else if (Units.Count == 0) Some = true;
        }

        /// <summary>Returns what is missing.</summary>
        public decimal Take(decimal amount, string unit)
        {
            if (Some) return 0;
            var left = Units.GetValueOrDefault(unit) - amount;
            // Rounding leaves crumbs, such as 0.01 of an onion.
            if (left < (unit is "g" or "ml" ? 1 : 0.05m)) Units.Remove(unit);
            else Units[unit] = left;
            return Math.Max(0, -left);
        }
    }

    Shelf Run(string name, DateTime until, ShoppingDay? list, Dictionary<string, Cover>? covers)
    {
        var count = _state.HomeItem(name);
        var start = count?.At.DateTime ?? DateTime.MinValue;
        var shelf = new Shelf();
        foreach (var a in count?.Amounts ?? [])
        {
            var (factor, unit) = In(name, a.Unit);
            shelf.Add(a.Amount * factor, unit, count!.Since);
        }

        // A tick is for the days from its shopping day on, also when it is made in the evening after cooking.
        static DateTime Earlier(DateTime a, DateTime b) => a < b ? a : b;
        var bought = _bought[name].Where(b => b.Day.Id != list?.Id && (count is null || b.Purchase.At > count.At))
            .Select(b => (When: Earlier(b.Purchase.At.DateTime, b.Day.Date.ToDateTime(default)), Bought: (Bought?)b, Use: (Use?)null))
            .Select(e => e.When < start ? e with { When = start } : e);
        var used = _uses[name].Where(u => u.When > start).Select(u => (u.When, Bought: (Bought?)null, Use: (Use?)u));
        foreach (var (when, b, use) in bought.Concat(used).Where(e => e.When <= until).OrderBy(e => e.When).ThenBy(e => e.Use is not null))
        {
            if (b is not null) { shelf.Add(b.Purchase.Amount, b.Unit, DateOnly.FromDateTime(when)); continue; }
            var (factor, unit) = use!.Amount is null && _state.ShopItem(name) is { } shop ? (1, shop.Unit) : In(name, use.Unit);
            Cover? cover = null;
            if (covers is not null && use.Date >= list!.Date && !covers.TryGetValue(unit, out cover))
                covers[unit] = cover = new() { Have = [.. shelf.Amounts.Where(a => a.Amount is null || use.Amount is null || a.Unit == unit)] };
            if (use.Amount is not { } amount)
            {
                if (cover is not null && shelf.IsEmpty) cover.LacksSome = true;
                continue;
            }
            var lack = shelf.Take(amount * factor, unit);
            if (cover is not null) (cover.Need, cover.Lack) = (cover.Need + amount * factor, cover.Lack + lack);
        }
        if (shelf.IsEmpty) shelf.Since = null;
        return shelf;
    }
}
