using MealPlanning.Core;
using static MealPlanning.Tests.Sample;

namespace MealPlanning.Tests;

public class PlanTests
{
    static PlanState With(PlanState s, Cooking c) => s with { Cookings = [c] };

    /// <summary>An older app, server or saved plan leaves out what it does not know. That must read as empty, not null.</summary>
    [Fact]
    public void Missing_fields_read_as_empty()
    {
        PlanChanges.Apply(new(), System.Text.Json.JsonSerializer.Deserialize("""{"meals":[{"id":"11111111-1111-1111-1111-111111111111","date":"2030-01-01","slot":"Lunch","parts":[{"kind":"Text","name":"x"}]}]}""", CoreJson.Default.ChangeSet)!);
        foreach (var type in new[] { typeof(PlanState), typeof(ChangeSet), typeof(Recipe), typeof(Cooking), typeof(CookItem), typeof(Meal), typeof(MealPart), typeof(ShoppingMark), typeof(ShopItem), typeof(Measure), typeof(HomeItem) })
        {
            var made = System.Text.Json.JsonSerializer.Deserialize("""{"id":"11111111-1111-1111-1111-111111111111","name":"x","key":"x","kind":"Text","date":"2030-01-01","slot":"Lunch","shoppingDayId":"11111111-1111-1111-1111-111111111111"}""", CoreJson.Default.GetTypeInfo(type)!)!;
            var nullable = new System.Reflection.NullabilityInfoContext();
            foreach (var p in type.GetProperties().Where(p => p.GetIndexParameters().Length == 0 && nullable.Create(p).ReadState == System.Reflection.NullabilityState.NotNull))
                Assert.True(p.GetValue(made) is not null, $"{type.Name}.{p.Name}");
        }
    }

    [Fact]
    public void A_plan_where_everything_fits_has_no_problems() => Assert.Empty(PlanCheck.Problems(Plan()));

    [Fact]
    public void Extra_portions_are_reported_as_unassigned()
    {
        var p = Assert.Single(PlanCheck.Problems(With(Plan(), Session with { Items = [CurryItem with { Portions = 5 }, RiceItem] })));
        Assert.Equal((ProblemKind.Unassigned, 2, CurryItem.Id), (p.Kind, p.Portions, p.CookItemId!.Value));
    }

    [Fact]
    public void When_there_are_too_few_portions_the_last_meal_goes_without()
    {
        var p = Assert.Single(PlanCheck.Problems(With(Plan(), Session with { Items = [CurryItem with { Portions = 2 }, RiceItem] })));
        Assert.Equal((ProblemKind.NoPortionLeft, Fri, MealSlot.Dinner), (p.Kind, p.Date, p.Slot!.Value));
    }

    [Theory]
    [InlineData(MealSlot.Lunch, false)]
    [InlineData(MealSlot.Dinner, true)]
    [InlineData(MealSlot.Snack, true)]
    public void Food_is_ready_from_the_ready_by_meal(MealSlot slot, bool ready) => Assert.Equal(ready, PlanCheck.IsReady(Session, Wed, slot));

    [Fact]
    public void Moving_cooking_later_lists_the_meals_that_come_too_early()
    {
        var impact = PlanCheck.Move(Plan(), Session.Id, Fri);
        Assert.All(impact.Meals, p => Assert.Equal(ProblemKind.NotCookedYet, p.Kind));
        Assert.Equal([Wed, Wed, Thu, Thu], impact.Meals.Select(p => p.Date));
        Assert.Null(impact.ShoppingAfterCooking);
    }

    [Fact]
    public void Moving_cooking_before_its_shopping_day_is_reported()
    {
        var impact = PlanCheck.Move(Plan(), Session.Id, Tue);
        Assert.Empty(impact.Meals);
        Assert.Equal(Wed, impact.ShoppingAfterCooking);
    }

    [Fact]
    public void Deleting_a_session_keeps_its_meals_and_marks_them()
    {
        var next = PlanChanges.Apply(Plan(), new() { DeleteCookings = [Session.Id] });
        Assert.Equal(6, next.Meals.Count);
        Assert.Equal(6, PlanCheck.Problems(next).Count(p => p.Kind == ProblemKind.CookingGone));
    }

    [Fact]
    public void A_change_with_one_bad_part_changes_nothing()
    {
        var s = Plan();
        Assert.Throws<PlanException>(() => PlanChanges.Apply(s, new()
        {
            Recipes = [Curry with { Name = "Renamed" }],
            Meals = [Meal(Sat, MealSlot.Lunch, new MealPart { Kind = PartKind.Text, Name = "Second lunch" })],
        }));
        Assert.Equal("Curry", s.Recipes[0].Name);
    }
}

public class AmountTests
{
    [Theory]
    [InlineData(450, "g", "450 g")]
    [InlineData(1.5, "kg", "1.5 kg")]
    [InlineData(2, "dl", "200 ml")]
    [InlineData(2.5, "", "2½")]
    [InlineData(0.3333333, "", "⅓")]
    [InlineData(0.9999999, "tbsp", "1 tbsp")]
    [InlineData(1.6666667, "Tablespoons", "1⅔ tbsp")]
    [InlineData(0.1, "tsp", "0.1 tsp")]
    [InlineData(4, "slices", "4 slices")]
    public void Amounts_read_naturally(double amount, string unit, string expected) => Assert.Equal(expected, Amounts.Format((decimal)amount, unit));
}

public class ShoppingTests
{
    static readonly DateTimeOffset T = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    static ShoppingLine Line(PlanState s, string name, ShoppingDay? day = null) => Shopping.List(s, day ?? ShopWed).Single(l => l.Name == name);
    static PlanState Mark(PlanState s, ShoppingMark m) => PlanChanges.ApplyMarks(s, [m]);
    static PlanState CurryPortions(PlanState s, int n) => s with { Cookings = [Session with { Items = [CurryItem with { Portions = n }, RiceItem] }] };

    [Fact]
    public void The_list_covers_everything_until_the_next_shopping_day()
    {
        var list = Shopping.List(Plan(), ShopWed).ToDictionary(l => l.Name, l => l.Amount);
        // One onion for the curry and half of one for Friday's wraps. Saturday's wraps are on the next list.
        Assert.Equal(new Dictionary<string, decimal?> { ["Bread"] = 80, ["Chicken"] = 450, ["Onion"] = 1.5m, ["Rice"] = 180, ["Salt"] = null, ["Tortilla"] = 2 }, list);
        Assert.Equal(["onion", "Tortilla"], Shopping.List(Plan(), ShopSat).Select(l => l.Name));
    }

    [Fact]
    public void Things_never_bought_are_left_off_every_list_until_bought_again()
    {
        var s = PlanChanges.Apply(Plan(), new() { DontBuy = [" ONION ", "onion", "salt", "Chick"] });
        Assert.Equal(["ONION", "salt", "Chick"], s.DontBuy);
        Assert.Equal(["Bread", "Chicken", "Rice", "Tortilla"], Shopping.List(s, ShopWed).Select(l => l.Name));
        Assert.Equal(["Tortilla"], Shopping.List(s, ShopSat).Select(l => l.Name));
        Assert.Contains(s.Recipes.Single(r => r.Id == Curry.Id).Ingredients, i => i.Name == "Onion");
        s = PlanChanges.Apply(s, new() { BuyAgain = ["Onion"] });
        Assert.Equal(1.5m, Line(s, "Onion").Amount);
        Assert.Throws<PlanException>(() => PlanChanges.Apply(s, new() { DontBuy = [" "] }));
    }

    static ShopItem Sold(string name, string unit, params decimal[] sizes) => new() { Name = name, Unit = unit, Sizes = sizes };
    static PlanState Shops(PlanState s, params ShopItem[] items) => PlanChanges.Apply(s, new() { ShopItems = items });
    static PlanState Buying(params Ingredient[] what) =>
        Plan() with { Recipes = [Curry with { Ingredients = what }], Meals = [], Cookings = [Session with { Items = [CurryItem] }] };

    [Theory]
    [InlineData(600, "ml", new[] { 500.0, 1000 }, "1 l")]
    [InlineData(1000.5, "ml", new[] { 500.0, 1000 }, "1 l")]
    [InlineData(1100, "ml", new[] { 500.0, 1000 }, "1 l + 500 ml")]
    [InlineData(700, "g", new[] { 400.0 }, "2 × 400 g")]
    [InlineData(250, "g", new[] { 200.0, 1000 }, "2 × 200 g")]
    [InlineData(850, "g", new[] { 100.0, 1000 }, "1 kg")]
    [InlineData(600, "g", new[] { 250.0, 400, 500 }, "400 g + 250 g")]
    [InlineData(3.5, "", new[] { 1.0 }, "4")]
    [InlineData(7, "", new[] { 6.0, 10 }, "10")]
    [InlineData(13, "", new[] { 6.0, 10 }, "10 + 6")]
    [InlineData(1.2, "bunch", new[] { 1.0 }, "2 bunch")]
    [InlineData(25000, "g", new[] { 1.0, 2, 5, 10, 20, 1000 }, "25 × 1 kg")]
    public void Buys_what_covers_the_need_with_little_too_much(double need, string unit, double[] sizes, string expected)
    {
        var item = Sold("x", unit, [.. sizes.Select(s => (decimal)s)]);
        var packages = item.Packages((decimal)need);
        Assert.Equal(expected, item.Describe(packages));
        Assert.True(packages.Sum(p => p.Count * p.Size) >= (decimal)need * 0.999m);
    }

    [Fact]
    public void Odd_sizes_do_not_make_the_list_slow()
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        foreach (var need in new[] { 4999m, 9999, 5000000, 0.001m }) Sold("x", "g", 1, 2, 3, 4, 5, 10000).Packages(need);
        foreach (var need in new[] { 777m, 5000, 12345 }) Sold("x", "g", 170, 230, 310, 370, 410, 530).Packages(need);
        Assert.True(time.ElapsedMilliseconds < 1000, $"{time.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void The_list_shows_what_shops_sell_and_what_is_needed()
    {
        var s = Shops(Buying(new("Milk", 600, "ml"), new("Apple", 3.5m), new("Cheese", 120, "g"), new("Honey", 45, "g")),
            Sold("milk", "l", 0.5m, 1), Sold("Apple", "", 1), Sold("Cheese", "g"));
        (string, string) Of(string name) => (Line(s, name).Text, Line(s, name).Exact);
        Assert.Equal(("1 l", "600 ml"), Of("Milk"));
        Assert.Equal(("4", "3½"), Of("Apple"));
        // Sold in any amount, and not known yet.
        Assert.Equal(("120 g", ""), Of("Cheese"));
        Assert.Equal(("45 g", ""), Of("Honey"));
    }

    [Fact]
    public void Different_units_become_one_line_when_a_measure_connects_them()
    {
        var s = Buying(new("Apple", 2), new("apple", 300, "g"), new("Tomato paste", 2, "tbsp"), new("Garlic", 3, "cloves"));
        Assert.Equal(2, Shopping.List(s, ShopWed).Count(l => l.Name.Equals("apple", StringComparison.OrdinalIgnoreCase)));
        Measure M(string unit, decimal amount, string to) => new() { Unit = unit, Amount = amount, In = to };
        s = Shops(s, Sold("Apple", "", 1) with { Measures = [M("", 180, "g")] },
            // By way of ml, which every spoon has.
            Sold("Tomato paste", "g", 200) with { Measures = [M("ml", 1.1m, "g")] },
            Sold("Garlic", "", 1) with { Measures = [M("", 10, "clove")] });
        Assert.Equal(["4", "1", "200 g"], Shopping.List(s, ShopWed).Select(l => l.Text));
        Assert.Equal("33 g", Line(s, "Tomato paste").Exact);
        Assert.All(Ingredients.Used(s), i => Assert.True(i.IsClear, i.Name));

        // Without a way to turn it, the amount keeps a line of its own.
        s = Shops(s, Sold("Apple", "", 1));
        Assert.Equal(["2", "300 g"], Shopping.List(s, ShopWed).Where(l => l.Name.Equals("apple", StringComparison.OrdinalIgnoreCase)).Select(l => l.Text));
        Assert.Equal(["g"], Ingredients.Used(s).Single(i => !i.IsClear).Unclear);
    }

    [Fact]
    public void What_is_left_in_a_package_covers_a_bigger_plan_until_the_next_shopping_day()
    {
        PlanState Milk(PlanState s, decimal ml) => s with { Recipes = [Curry with { Ingredients = [new("Milk", ml, "ml")] }] };
        var s = Shops(Buying(new Ingredient("Milk", 600, "ml")), Sold("Milk", "ml", 500, 1000));
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Milk"), true, T));
        Assert.Equal((true, "1 l"), (Line(s, "Milk").Checked, Line(s, "Milk").Text));
        Assert.True(Line(Milk(s, 900), "Milk").Checked);

        s = Milk(s, 1200);
        Assert.Equal((false, "500 ml", "200 ml"), (Line(s, "Milk").Checked, Line(s, "Milk").Text, Line(s, "Milk").Exact));
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Milk"), true, T.AddMinutes(1)));
        Assert.True(Line(Milk(s, 1500), "Milk").Checked);
        Assert.False(Line(Milk(s, 1600), "Milk").Checked);
    }

    [Fact]
    public void A_package_that_is_a_hair_too_small_can_be_ticked_off()
    {
        var s = Shops(Buying(new Ingredient("Milk", 1000.5m, "ml")), Sold("Milk", "ml", 1000));
        Assert.Equal("1 l", Line(s, "Milk").Text);
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Milk"), true, T));
        Assert.True(Line(s, "Milk").Checked);
    }

    [Fact]
    public void Ticks_and_edits_survive_a_new_shop_size()
    {
        var s = Buying(new("Apple", 360, "g"), new("Pear", 360, "g"), new("Plum", 360, "g"));
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Apple"), true, T));
        s = Mark(s, Shopping.SetAmount(s, ShopWed, Line(s, "Pear"), 540, T));
        s = Mark(s, Shopping.Remove(s, ShopWed, Line(s, "Plum"), T));
        s = Shops(s, [.. new[] { "Apple", "Pear", "Plum" }.Select(n => Sold(n, "", 1) with { Measures = [new() { Unit = "", Amount = 180, In = "g" }] })]);
        Assert.Equal((true, "2"), (Line(s, "Apple").Checked, Line(s, "Apple").Text));
        Assert.Equal("3", Line(s, "Pear").Text);
        Assert.DoesNotContain(Shopping.List(s, ShopWed), l => l.Name == "Plum");
        // Ticking keeps the amount that was typed in.
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Pear"), true, T.AddMinutes(1)));
        Assert.Equal((true, "3"), (Line(s, "Pear").Checked, Line(s, "Pear").Text));
    }

    [Fact]
    public void Shop_sizes_are_replaced_by_name_and_checked()
    {
        var s = Shops(Plan(), Sold("Milk", "l", 1, 0.5m), Sold("Rice", "kg", 1));
        s = Shops(s, Sold(" milk ", "ml", 750));
        Assert.Equal([750m], s.ShopItem("Milk")!.Sizes);
        Assert.Equal(("g", 1000m), (s.ShopItem("rice")!.Unit, s.ShopItem("rice")!.Sizes[0]));
        s = PlanChanges.Apply(s, new() { DeleteShopItems = ["MILK"] });
        Assert.Null(s.ShopItem("Milk"));
        Assert.Throws<PlanException>(() => Shops(s, Sold("Milk", "ml", 0)));
        Assert.Throws<PlanException>(() => Shops(s, Sold("Milk", "ml", 1), Sold("milk", "ml", 2)));
    }

    [Fact]
    public void Amounts_follow_the_portions_cooked() => Assert.Equal(600, Line(CurryPortions(Plan(), 4), "Chicken").Amount);

    [Fact]
    public void Ticks_survive_plan_changes_and_only_the_extra_amount_comes_back()
    {
        var s = Plan();
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Chicken"), true, T));
        Assert.True(Line(s, "Chicken").Checked);
        Assert.True(Line(CurryPortions(s, 2), "Chicken").Checked);

        var more = CurryPortions(s, 4);
        var line = Line(more, "Chicken");
        Assert.Equal((false, 150m), (line.Checked, line.Amount!.Value));
        more = Mark(more, Shopping.Tick(more, ShopWed, line, true, T.AddMinutes(1)));
        Assert.True(Line(more, "Chicken").Checked);
    }

    [Fact]
    public void Manual_edits_survive_plan_changes()
    {
        var s = Plan();
        s = Mark(s, Shopping.SetAmount(s, ShopWed, Line(s, "Chicken"), 500, T));
        s = Mark(s, Shopping.Remove(s, ShopWed, Line(s, "Salt"), T));
        s = Mark(s, Shopping.AddManual(ShopWed, "Dish soap", T));
        s = CurryPortions(s, 5);
        Assert.Equal(500, Line(s, "Chicken").Amount);
        Assert.DoesNotContain(Shopping.List(s, ShopWed), l => l.Name == "Salt");
        Assert.True(Line(s, "Dish soap").Manual);
    }

    [Fact]
    public void Late_or_repeated_ticks_never_undo_newer_ones()
    {
        var s = Plan();
        var on = Shopping.Tick(s, ShopWed, Line(s, "Rice"), true, T);
        s = Mark(s, on);
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Rice"), false, T.AddMinutes(5)));
        var revision = s.Revision;
        s = Mark(s, on);
        Assert.False(Line(s, "Rice").Checked);
        Assert.Equal(revision, s.Revision);
    }

    [Fact]
    public void Moving_a_shopping_day_keeps_its_ticks()
    {
        var s = Plan();
        s = Mark(s, Shopping.Tick(s, ShopWed, Line(s, "Rice"), true, T));
        var moved = ShopWed with { Date = Tue };
        s = PlanChanges.Apply(s, new() { ShoppingDays = [moved] });
        Assert.True(Line(s, "Rice", moved).Checked);
    }
}
