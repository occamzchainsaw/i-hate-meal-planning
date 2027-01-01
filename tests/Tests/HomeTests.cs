using MealPlanning.Core;
using static MealPlanning.Tests.Sample;

namespace MealPlanning.Tests;

/// <summary>The sample plan uses 180 g rice, 450 g chicken and an onion on Wednesday evening, and 2 tortillas on Friday and on Saturday.</summary>
public class HomeTests
{
    static readonly TimeSpan Zone = TimeSpan.FromHours(2);
    static DateTimeOffset At(DateOnly day, int hour) => new(day.ToDateTime(new(hour, 0)), Zone);
    static PlanState Count(PlanState s, string name, decimal? amount, string unit, DateTimeOffset at) =>
        PlanChanges.Apply(s, new() { Home = [Home.Count(s, name, amount == 0 ? [] : [new(amount, unit)], at)] });
    static PlanState Shops(PlanState s, params ShopItem[] items) => PlanChanges.Apply(s, new() { ShopItems = items });
    static ShoppingLine Line(PlanState s, string name, ShoppingDay? day = null) => Shopping.List(s, day ?? ShopWed).Single(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    static PlanState Tick(PlanState s, string name, DateTimeOffset at, ShoppingDay? day = null, bool on = true) =>
        PlanChanges.ApplyMarks(s, [Shopping.Tick(s, day ?? ShopWed, Line(s, name, day), on, at)]);
    static string Stock(PlanState s, string name, DateOnly day, int hour) => new Home(s).At(day.ToDateTime(new(hour, 0))).FirstOrDefault(h => h.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Text ?? "";

    [Fact]
    public void A_count_goes_down_as_the_plan_uses_it()
    {
        var s = Count(Plan(), "rice", 500, "g", At(Tue, 9));
        Assert.Equal(["500 g", "500 g", "320 g", "320 g"], [Stock(s, "Rice", Tue, 9), Stock(s, "Rice", Wed, 12), Stock(s, "Rice", Wed, 20), Stock(s, "Rice", Sat, 20)]);
        // Changing the plan corrects it, without a new count.
        Assert.Equal("500 g", Stock(PlanChanges.Apply(s, new() { DeleteCookings = [Session.Id] }), "Rice", Sat, 20));
        // A new count wins over everything, and dinner is not taken off it again.
        s = Count(s, "Rice", 0.4m, "kg", At(Wed, 21));
        Assert.Equal("400 g", Stock(s, "Rice", Sat, 20));
        Assert.Single(s.Home);
        s = Count(s, "Rice", 0, "", At(Thu, 9));
        Assert.Equal("", Stock(s, "Rice", Sat, 20));
    }

    [Fact]
    public void What_is_ticked_off_is_added_and_the_rest_of_the_package_covers_the_next_list()
    {
        var s = Shops(Plan(), new ShopItem { Name = "Tortilla", Sizes = [6] }, new ShopItem { Name = "Chicken", Unit = "g", Sizes = [500] });
        s = Tick(Tick(s, "Tortilla", At(Wed, 12)), "Chicken", At(Wed, 12));
        Assert.Equal(["6", "4", "500 g", "50 g"], [Stock(s, "Tortilla", Wed, 13), Stock(s, "Tortilla", Fri, 15), Stock(s, "Chicken", Wed, 13), Stock(s, "Chicken", Thu, 9)]);
        var next = Line(s, "Tortilla", ShopSat);
        Assert.Equal((true, "4", "2"), (next.AtHome, next.Home, next.Exact));
        // The list it was bought on does not change because of that.
        Assert.Equal((true, "6", false), (Line(s, "Tortilla").Checked, Line(s, "Tortilla").Text, Line(s, "Tortilla").AtHome));

        s = Tick(s, "Tortilla", At(Wed, 13), on: false);
        Assert.Equal("", Stock(s, "Tortilla", Wed, 14));
        Assert.Equal("6", Line(s, "Tortilla", ShopSat).Text);
    }

    [Fact]
    public void The_list_only_asks_for_what_is_missing()
    {
        var s = Count(Plan(), "Rice", 100, "g", At(Wed, 9));
        Assert.Equal(("80 g", "180 g", "100 g", false), (Line(s, "Rice").Text, Line(s, "Rice").Exact, Line(s, "Rice").Home, Line(s, "Rice").AtHome));
        Assert.Equal("1 kg", Line(Shops(s, new ShopItem { Name = "Rice", Unit = "g", Sizes = [1000] }), "Rice").Text);
        Assert.True(Line(Count(s, "Rice", 180, "g", At(Wed, 10)), "Rice").AtHome);

        // Having some is enough for any amount, and salt never has one.
        foreach (var name in new[] { "Rice", "Salt" })
        {
            var line = Line(Count(s, name, null, "", At(Wed, 10)), name);
            Assert.Equal((true, Home.Some), (line.AtHome, line.Home));
        }
        s = Tick(s, "Salt", At(Wed, 12));
        Assert.True(Line(s, "Salt").Checked);
        Assert.Equal(Home.Some, Stock(s, "Salt", Sat, 9));
        Assert.Equal("", Stock(Count(s, "Salt", 0, "", At(Thu, 9)), "Salt", Sat, 9));
    }

    [Fact]
    public void What_is_used_before_the_shopping_day_is_not_there_for_the_list()
    {
        var s = Count(Plan(), "Tortilla", 3, "", At(Tue, 9));
        Assert.True(Line(s, "Tortilla").AtHome);
        Assert.Equal(("1", "2", "1"), (Line(s, "Tortilla", ShopSat).Text, Line(s, "Tortilla", ShopSat).Exact, Line(s, "Tortilla", ShopSat).Home));
    }

    [Fact]
    public void A_line_comes_back_when_a_count_shows_that_there_is_too_little()
    {
        var s = Tick(Plan(), "Tortilla", At(Wed, 12));
        Assert.True(Line(Count(s, "Tortilla", 2, "", At(Thu, 9)), "Tortilla").Checked);
        s = Count(s, "Tortilla", 1, "", At(Thu, 9));
        Assert.Equal((false, "1"), (Line(s, "Tortilla").Checked, Line(s, "Tortilla").Text));
        Assert.StartsWith("You have less than planned.", Line(s, "Tortilla").Why);
        s = Tick(s, "Tortilla", At(Thu, 12));
        Assert.True(Line(s, "Tortilla").Checked);
        Assert.Equal("2", Stock(s, "Tortilla", Thu, 13));
    }

    [Fact]
    public void A_list_ticked_off_late_in_the_evening_still_covers_that_day()
    {
        var s = Tick(Plan(), "Rice", At(Wed, 22));
        Assert.Equal("", Stock(s, "Rice", Thu, 9));
        // But it is added to a count that was made before it.
        s = Tick(Count(Plan(), "Rice", 100, "g", At(Wed, 9)), "Rice", At(Wed, 12));
        Assert.Equal("180 g", Stock(s, "Rice", Wed, 13));
    }

    [Fact]
    public void Each_tick_counts_from_when_it_was_made()
    {
        PlanState Rice(PlanState s, int portions) => s with { Cookings = [Session with { Items = [CurryItem, RiceItem with { Portions = portions }] }] };
        var s = Tick(Plan(), "Rice", At(Wed, 10));
        s = Count(s, "Rice", 150, "g", At(Wed, 11));
        s = Rice(s, 4);
        Assert.Equal("90 g", Line(s, "Rice").Text);
        s = Tick(s, "Rice", At(Wed, 12));
        // Only the second one is added to the count.
        Assert.Equal("240 g", Stock(s, "Rice", Wed, 13));
        Assert.Equal(270, s.Marks.Single().CheckedAmount);
    }

    [Fact]
    public void A_new_shop_size_does_not_count_a_tick_twice()
    {
        var s = Tick(Plan(), "Chicken", At(Wed, 12));
        ShopItem pieces = new() { Name = "Chicken", Sizes = [1], Measures = [new() { Unit = "", Amount = 150, In = "g" }] };
        s = Shops(s, pieces);
        Assert.Equal("3", Stock(s, "Chicken", Wed, 13));
        Assert.True(Line(s, "Chicken").Checked);
        s = Tick(Tick(s, "Chicken", At(Wed, 14), on: false), "Chicken", At(Wed, 15));
        Assert.Equal(2, s.Marks.Count);
        Assert.Equal("3", Stock(s, "Chicken", Wed, 16));
        // Ticks from before version 0.6.0 have no list of purchases.
        s = Plan();
        s = PlanChanges.ApplyMarks(s, [new() { ShoppingDayId = ShopWed.Id, Key = "chicken|g", Checked = true, CheckedAmount = 500, UpdatedAt = At(Wed, 12) }]);
        Assert.Equal("50 g", Stock(s, "Chicken", Thu, 9));
    }

    [Fact]
    public void It_knows_how_long_something_has_been_there()
    {
        DateOnly Since(PlanState s, DateOnly day) => new Home(s).At(day.ToDateTime(new(9, 0))).Single(h => h.Name.Equals("Rice", StringComparison.OrdinalIgnoreCase)).Since;
        var s = Count(Plan(), "Rice", 500, "g", At(Tue, 9));
        s = Count(s, "Rice", 300, "g", At(Thu, 9));
        Assert.Equal(Tue, Since(s, Thu));
        s = Count(Count(s, "Rice", 0, "", At(Fri, 9)), "Rice", 1, "kg", At(Sat, 9));
        Assert.Equal(Sat, Since(s, Sat));
    }

    [Fact]
    public void Amounts_that_do_not_fit_together_stay_apart_and_Claude_is_asked_for_a_measure()
    {
        var s = Shops(Plan(), new ShopItem { Name = "Chicken", Unit = "g", Sizes = [500] });
        s = Count(s, "Chicken", 2, "", At(Wed, 9));
        Assert.Equal("500 g", Line(s, "Chicken").Text);
        Assert.Equal([""], Ingredients.Used(s).Single(i => i.Name == "Chicken").Unclear);
        s = Shops(s, new ShopItem { Name = "Chicken", Unit = "g", Sizes = [500], Measures = [new() { Unit = "", Amount = 250, In = "g" }] });
        Assert.True(Line(s, "Chicken").AtHome);
        Assert.Equal("500 g", Stock(s, "Chicken", Wed, 9));
        Assert.Throws<PlanException>(() => PlanChanges.Apply(s, new() { Home = [new() { Name = "Rice", Amounts = [new(-1, "g")] }] }));
    }

    /// <summary>Whatever the plan, sizes and counts: after ticking off a whole list nothing on it is missing.</summary>
    [Fact]
    public void Ticking_off_the_whole_list_always_covers_the_plan()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            string[] names = ["A", "B", "C", "D"], units = ["g", "", "tbsp"];
            decimal Some(int max) => random.Next(1, max * 4) / 4m;
            List<Recipe> recipes = [.. Enumerable.Range(0, 3).Select(r => new Recipe
            {
                Id = Guid.NewGuid(), Name = $"R{r}", Portions = random.Next(1, 4),
                Ingredients = [.. names.Where(_ => random.Next(3) > 0).Select(n => new Ingredient(n, random.Next(8) == 0 ? null : Some(600), units[random.Next(3)]))],
            })];
            var s = new PlanState
            {
                Recipes = recipes,
                ShoppingDays = [new(Guid.NewGuid(), Wed), new(Guid.NewGuid(), Wed.AddDays(random.Next(2, 5))), new(Guid.NewGuid(), Wed.AddDays(7))],
                Cookings = [.. Enumerable.Range(0, 10).Select(d => new Cooking
                {
                    Id = Guid.NewGuid(), Date = Wed.AddDays(d), ReadyBy = (MealSlot)random.Next(4),
                    Items = [new() { Id = Guid.NewGuid(), Name = "x", RecipeId = recipes[random.Next(3)].Id, Portions = random.Next(1, 5) }],
                })],
                ShopItems = [.. names.Where(_ => random.Next(2) == 0).Select(n => new ShopItem
                {
                    Name = n, Unit = units[random.Next(2)], Sizes = [.. Enumerable.Range(0, random.Next(4)).Select(_ => Some(900)).Distinct().Order()],
                    Measures = random.Next(3) == 0 ? [] : [new() { Unit = "", Amount = Some(200), In = "g" }, new() { Unit = "tbsp", Amount = 15, In = "g" }],
                })],
            };
            foreach (var n in names.Where(_ => random.Next(2) == 0)) s = Count(s, n, random.Next(6) switch { 0 => 0, 1 => null, _ => Some(1500) }, units[random.Next(3)], At(Tue, 9));

            foreach (var day in s.ShoppingDays)
            {
                if (random.Next(3) == 0) s = Count(s, names[random.Next(4)], Some(1000), "g", At(day.Date, 8));
                foreach (var line in Shopping.List(s, day).Where(l => !l.AtHome && !l.Checked))
                    s = PlanChanges.ApplyMarks(s, [Shopping.Tick(s, day, line, true, At(day.Date, 9))]);
                foreach (var line in Shopping.List(s, day)) Assert.True(line.Checked || line.AtHome, $"Seed {seed}, {day.Date}: {line}");
                // The next list does not change that.
                foreach (var before in s.ShoppingDays.Where(d => d.Date < day.Date && s.Home.All(h => h.At < At(d.Date, 9))))
                    Assert.All(Shopping.List(s, before), l => Assert.True(l.Checked || l.AtHome, $"Seed {seed}, {before.Date} after {day.Date}: {l}"));
            }
            Assert.All(new Home(s).At(DateTime.MaxValue), h => Assert.All(h.Amounts, a => Assert.True(a.Amount is null or > 0)));
        }
    }

    /// <summary>Goes through the days with pencil and paper, without the app's own calculation: shopping in the morning, then the meals.</summary>
    [Fact]
    public void Nothing_runs_out_and_nothing_is_bought_for_no_reason_even_when_the_plan_grows_after_shopping()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var size = random.Next(3) * 250m;
            List<ShoppingDay> days = [new(Guid.NewGuid(), Wed), new(Guid.NewGuid(), Wed.AddDays(3)), new(Guid.NewGuid(), Wed.AddDays(6))];
            var portions = Enumerable.Range(0, 9).Select(_ => random.Next(1, 6)).ToArray();
            PlanState Planned(PlanState s) => s with
            {
                Cookings = [.. portions.Select((n, d) => new Cooking { Id = Guid.NewGuid(), Date = Wed.AddDays(d), Items = [new() { Id = Guid.NewGuid(), Name = "Rice", AmountPerPortion = 70, Unit = "g", Portions = n }] })],
            };
            var start = random.Next(3) * 300m;
            var s = Count(Planned(new() { ShoppingDays = days, ShopItems = size == 0 ? [] : [new() { Name = "Rice", Unit = "g", Sizes = [size] }] }), "Rice", start, "g", At(Tue, 9));

            void Shop(ShoppingDay day, int hour)
            {
                foreach (var l in Shopping.List(s, day).Where(l => !l.AtHome && !l.Checked)) s = PlanChanges.ApplyMarks(s, [Shopping.Tick(s, day, l, true, At(day.Date, hour))]);
            }
            foreach (var day in days)
            {
                Shop(day, 9);
                if (random.Next(2) == 0) continue;
                portions[day.Date.DayNumber - Wed.DayNumber + random.Next(3)] += random.Next(1, 9);
                s = Planned(s);
                Shop(day, 10);
            }

            var left = start;
            for (var d = 0; d < portions.Length; d++)
            {
                var day = days.FirstOrDefault(x => x.Date == Wed.AddDays(d));
                if (day is not null)
                {
                    var bought = s.Marks.Where(m => m.ShoppingDayId == day.Id).Sum(m => m.CheckedAmount ?? 0);
                    var needed = portions.Skip(d).Take(3).Sum() * 70 - left;
                    // At most one package too many for each of the two times.
                    Assert.True(bought <= Math.Max(0, needed) + 2 * size + 2, $"Seed {seed}, day {d}: bought {bought} for {needed}");
                    left += bought;
                }
                left -= portions[d] * 70;
                Assert.True(left > -2 - size / 500, $"Seed {seed}, day {d}: {-left} g missing");
                Assert.Equal((double)Math.Max(0, left), (double)(new Home(s).At(Wed.AddDays(d).ToDateTime(new(21, 0))).SingleOrDefault()?.Amounts[0].Amount ?? 0), 2.5);
            }
        }
    }
}
