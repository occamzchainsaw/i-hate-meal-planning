namespace MealPlanning.Core;

/// <param name="Amount">What to buy, in g, ml or the unit as written. Rounded up to what the shop sells, if that is known.</param>
/// <param name="Text">The same for reading, such as "2 × 400 g".</param>
/// <param name="Exact">What the plan really needs, for reading. Empty if that is what to buy.</param>
/// <param name="Bought">What is already ticked off, when the plan has come to need more than that.</param>
/// <param name="Why">What it is for.</param>
/// <param name="Mark">What the user did to this line so far.</param>
/// <param name="Home">What there is at home of it, for reading. Empty if there is none.</param>
/// <param name="AtHome">True if that is enough, so there is nothing to buy.</param>
public sealed record ShoppingLine(string Key, string Name, decimal? Amount, string Unit, string Text, string Exact, decimal? Bought, string Why, bool Checked, bool Manual, ShoppingMark? Mark, string Home = "", bool AtHome = false)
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

        var home = new Home(state);
        var needs = new Dictionary<string, Need>();
        foreach (var use in Home.Uses(state).Where(u => Covers(u.Date)))
        {
            var (_, u) = Amounts.Base(use.Unit);
            var written = Key(use.Name, u);
            var shop = state.ShopItem(use.Name);
            // In the shop's unit, so 2 apples and 300 g of apples become one line.
            var turned = use.Amount is null ? 1 : shop?.Factor(u);
            if (shop is not null && turned is not null) u = shop.Unit;
            else shop = null;
            var key = Key(use.Name, u);
            if (!needs.TryGetValue(key, out var need)) needs[key] = need = new(use.Name.Trim(), u, shop);
            need.Written[written] = turned ?? 1;
            need.HasAmount |= use.Amount is not null;
            if (!need.Why.Contains(use.Why)) need.Why.Add(use.Why);
        }

        var marks = state.Marks.Where(m => m.ShoppingDayId == day.Id).ToDictionary(m => m.Key);
        var lines = new List<ShoppingLine>();
        foreach (var (key, need) in needs)
        {
            var mark = marks.GetValueOrDefault(key);
            // A shop size can change the unit of a line that already has a tick or an edit.
            if (mark is null && need.Written.Count == 1 && need.Written.First() is var (written, turned) && marks.TryGetValue(written, out var old))
                mark = old with { Key = key, CheckedAmount = old.CheckedAmount * turned, AmountOverride = old.AmountOverride * turned, Purchases = [.. old.Bought.Select(p => p with { Amount = p.Amount * turned })] };
            if (mark is { Removed: true }) continue;

            var ticked = mark is { Checked: true };
            var why = string.Join(", ", need.Why);
            var cover = home.Covers(need.Name, day, NextShop(state, day)).GetValueOrDefault(need.Unit);
            var have = mark?.AmountOverride is null ? Home.Describe(cover?.Have ?? []) : "";

            // What is still to buy. Null if it has no amount, as with salt.
            decimal? open;
            bool enough;
            if (mark?.AmountOverride is { } own)
            {
                open = ticked ? own - (mark.CheckedAmount ?? own) : own;
                enough = open <= 0.01m;
            }
            else if (!need.HasAmount)
            {
                open = null;
                enough = ticked || cover is not { LacksSome: true };
            }
            else
            {
                List<decimal?> bought = [.. home.BoughtFor(need.Name, need.Unit, day)];
                var lack = cover?.Lack ?? 0;
                open = bought.Contains(null) ? 0 : lack - bought.Sum();
                // Packages may be that much too small.
                enough = open <= Math.Max(0.01m, lack * 0.0011m);
            }

            if (enough && !ticked)
            {
                // Without a cover it was used before the last count.
                if (cover is not null)
                    lines.Add(new(key, need.Name, need.HasAmount ? cover.Need : null, need.Unit, have, need.HasAmount ? Amounts.Format(cover.Need, need.Unit) : "", null, why, false, false, mark, have, true));
                continue;
            }

            var amount = enough ? mark!.CheckedAmount : open;
            var (text, exact) = (Amounts.Format(amount, need.Unit), "");
            if (!enough && ticked)
            {
                why = (state.HomeItem(need.Name)?.At > mark!.Bought[^1].At ? "You have less than planned. " : "More than you ticked off. ") + why;
                have = "";
            }
            if (amount is { } a && mark?.AmountOverride is null && need.Shop?.Packages(a) is { Count: > 0 } packages)
            {
                text = need.Shop.Describe(packages);
                var total = packages.Sum(p => p.Count * p.Size);
                if (Math.Abs(total - a) > a / 1000) exact = Amounts.Format(a, need.Unit);
                amount = total;
            }
            if (have != "" && !enough) exact = Amounts.Format(cover!.Need, need.Unit);
            lines.Add(new(key, need.Name, amount, need.Unit, text, exact, ticked && !enough ? mark!.CheckedAmount : null, why, enough, false, mark, enough ? "" : have));
        }
        foreach (var mark in marks.Values.Where(m => m.ManualName is not null && !m.Removed).OrderBy(m => m.Key))
            lines.Add(new(mark.Key, mark.ManualName!, null, "", "", "", null, "Added by you", mark.Checked, true, mark));
        return [.. lines.OrderBy(l => l.Manual).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)];
    }

    static ShoppingMark Current(PlanState state, ShoppingDay day, ShoppingLine line, DateTimeOffset now)
    {
        var mark = state.Marks.FirstOrDefault(m => m.ShoppingDayId == day.Id && m.Key == line.Key) ?? line.Mark ?? new ShoppingMark { ShoppingDayId = day.Id, Key = line.Key };
        return mark with { UpdatedAt = now, Purchases = mark.Bought };
    }

    public static ShoppingMark Tick(PlanState state, ShoppingDay day, ShoppingLine line, bool on, DateTimeOffset now)
    {
        var mark = Current(state, day, line, now);
        return on
            ? mark with { Checked = true, CheckedAmount = line.Total, Purchases = [.. mark.Purchases, new(now, line.Amount)] }
            : mark with { Checked = false, CheckedAmount = null, Purchases = [] };
    }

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
        public bool HasAmount { get; set; }
        public List<string> Why { get; } = [];
    }
}
