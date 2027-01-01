using System.ComponentModel;
using MealPlanning.Core;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace MealPlanning.Server;

public sealed record IngredientInput(string Name, [property: Description("Leave out for things like salt.")] decimal? Amount = null, [property: Description("g, kg, ml, l, tbsp, tsp, or empty for a count.")] string? Unit = null);

public sealed record MeasureInput(
    [property: Description("The recipe's unit, such as tbsp or clove. Empty for one piece.")] string Unit,
    decimal Amount,
    [property: Description("The unit of the amount, such as g. Empty for pieces.")] string In);

public sealed record IngredientShopInput(
    [property: Description("Exactly as written in the recipes. Upper and lower case do not matter. 'Water' does not cover 'water or stock'.")] string Name,
    [property: Description("True for what is never bought. Only tap water, or what the user says they never buy. False puts it back on the lists. Leave out to change nothing.")] bool? DontBuy = null,
    [property: Description("What the shop measures it in: g, kg, ml, l, or a unit such as bunch. Empty for things that are counted, such as apples and eggs.")] string? SoldIn = null,
    [property: Description("The usual package sizes in that unit: [500, 1000] for milk in ml, [6, 10] for eggs, [1] for single pieces. Leave out if any amount can be bought.")] IReadOnlyList<decimal>? Sizes = null,
    [property: Description("What the recipe's units are in the shop's unit, or on the way to it: 1 piece = 180 g for apples written in g but sold by the piece, 1 tbsp = 15 g for a paste. 1 tbsp = 15 ml and 1 tsp = 5 ml are already known.")] IReadOnlyList<MeasureInput>? Measures = null);

public sealed record RecipeInput(
    string Name,
    [property: Description("How many portions the ingredient amounts make.")] int Portions,
    IReadOnlyList<IngredientInput> Ingredients,
    IReadOnlyList<string> Steps,
    [property: Description("Give the id of an existing recipe to replace it. Leave out for a new one.")] Guid? Id = null,
    int? Minutes = null,
    int? KcalPerPortion = null,
    string? Notes = null);

public sealed record CookItemInput(
    int Portions,
    [property: Description("Your own label, such as 'curry-wed', so meals in the same call can refer to this food.")] string? Key = null,
    [property: Description("Id of an existing cooked item, to keep the meals already linked to it.")] Guid? Id = null,
    [property: Description("Name or id of a stored recipe. Leave out for a plain item such as rice.")] string? Recipe = null,
    [property: Description("For plain items: the name.")] string? Name = null,
    [property: Description("For plain items: what one portion takes, for the shopping list.")] decimal? AmountPerPortion = null,
    string? Unit = null);

public sealed record CookingInput(
    DateOnly Date,
    IReadOnlyList<CookItemInput> Items,
    [property: Description("The first meal of that day the food is ready for.")] MealSlot ReadyBy = MealSlot.Dinner,
    [property: Description("Total time for the whole session.")] int? Minutes = null,
    [property: Description("Id of an existing session to change it.")] Guid? Id = null);

public sealed record MealPartInput(
    [property: Description("Cooked: a portion from a cooking session. Quick: a stored recipe made when it is eaten. Item: something with an amount, such as bread. Text: anything else; never on the shopping list.")] PartKind Kind,
    [property: Description("For Cooked: the key used in this call, or the id of an existing cooked item.")] string? Cooked = null,
    [property: Description("For Quick: name or id of a stored recipe.")] string? Recipe = null,
    [property: Description("For Item and Text.")] string? Name = null,
    int Portions = 1,
    decimal? Amount = null,
    string? Unit = null);

public sealed record MealInput(DateOnly Date, MealSlot Slot, IReadOnlyList<MealPartInput> Parts);

public sealed record RecipeSummary(Guid Id, string Name, int Portions, int? Minutes, int? KcalPerPortion);
public sealed record PlanView(DateOnly From, DateOnly To, IReadOnlyList<Cooking> Cookings, IReadOnlyList<Meal> Meals, IReadOnlyList<DateOnly> ShoppingDays, IReadOnlyList<ProblemView> Problems,
    [property: Description("Ingredients used here that need set_ingredients.")] IReadOnlyList<IngredientView> IngredientsToDo,
    [property: Description("What should be at home when this range starts, or now if it has started.")] IReadOnlyList<HomeView> AtHome);
public sealed record HomeView(string Name, [property: Description("An estimate. 'Have it' if the amount is not known.")] string Amount, [property: Description("The oldest of it has been there since then.")] DateOnly Since);
public sealed record HomeInput(
    [property: Description("The name the recipes use, if they use it.")] string Name,
    [property: Description("What is there now, in total. Leave out if it is there but the amount does not matter, as with salt. 0 if it is gone.")] decimal? Amount = null,
    [property: Description("g, kg, ml, l, tbsp, tsp, or empty for a count.")] string? Unit = null);
public sealed record RecipesSaved(IReadOnlyList<RecipeSummary> Recipes, [property: Description("Ingredients in these recipes that need set_ingredients.")] IReadOnlyList<IngredientView> IngredientsToDo);
public sealed record IngredientsSaved([property: Description("Left as they were, because the user set their sizes.")] IReadOnlyList<string> KeptAsUserSet, IReadOnlyList<IngredientView> StillToDo);
public sealed record IngredientView(string Name, [property: Description("The units the recipes and the plan use for it.")] IReadOnlyList<string> Units, ShopItem? Shop, bool DontBuy, string? ToDo)
{
    public static IngredientView Of(IngredientUse i) => new(i.Name, i.Units, i.Shop, i.DontBuy, i.IsClear ? null
        : i.Shop is null ? "Say how it is sold, or that it is never bought."
        : $"Add a measure that turns {string.Join(" and ", i.Unclear.Select(Unit))} into {Unit(i.Shop.Unit)}. Give its sizes again in the same call.");

    static string Unit(string u) => u == "" ? "pieces" : u;
}
public sealed record ProblemView(DateOnly Date, MealSlot? Slot, string Problem);
public sealed record ShoppingView(DateOnly Date, DateOnly? NextShoppingDay, IReadOnlyList<ShoppingItemView> Items, [property: Description("Needed, but there should be enough of it at home.")] IReadOnlyList<HomeCoverView> AtHome);
public sealed record HomeCoverView(string Name, string Have, string? Needed, string For);
public sealed record ShoppingItemView(string Name, [property: Description("What to buy, in sizes the shop sells if those are known.")] string Buy, [property: Description("What the plan needs, if that is less.")] string? Needed, string For, bool InBasket);

[McpServerToolType]
public sealed class McpTools(Store store)
{
    public const string Instructions = """
        A meal planner in which cooking and eating are planned separately. A cooking session on one day makes portions,
        and meals on that day or later use them up. Quick recipes are made when they are eaten. Shopping days are part of
        the plan: each list is worked out from the plan and covers everything until the next shopping day, so never add
        recipe ingredients to a list by hand.
        Every time the user asks you to plan meals, first show them what get_plan returns as being at home, ask whether the amounts
        are right, and wait for the answer. They are estimates: what was ticked off on a shopping list is added, and what the plan
        cooks and eats is taken off by itself. Correct them with set_at_home. Then plan meals that use up what is there, first what
        spoils soonest. The shopping list leaves out what is at home.
        To plan a week, call get_recipes and get_plan, then save the whole week with one save_plan call. It is saved completely
        or not at all. Read the problems it returns: they show meals without food and portions without a meal.
        The list rounds amounts up to what shops sell. For that it has to know, once for each ingredient name, how the thing is
        sold. When a call returns ingredients to do, describe them all in one set_ingredients call right away, from what you know
        about usual sizes where the user lives. Do not ask the user for them.
        Give the same ingredient the same name everywhere, so the shopping list can add the amounts up.
        """;

    [McpServerTool(Name = "get_recipes", ReadOnly = true), Description("Lists the stored recipes, without ingredients or steps.")]
    public IReadOnlyList<RecipeSummary> GetRecipes([Description("Only recipes whose name contains this.")] string? search = null) =>
        [.. store.State.Recipes.Where(r => !r.Archived && (search is null || r.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.Name).Select(r => new RecipeSummary(r.Id, r.Name, r.Portions, r.Minutes, r.KcalPerPortion))];

    [McpServerTool(Name = "get_recipe", ReadOnly = true), Description("Returns one recipe with its ingredients and steps.")]
    public Recipe GetRecipe([Description("Name or id.")] string recipe) => Guard(() => Find(store.State.Recipes, recipe));

    [McpServerTool(Name = "save_recipes", Destructive = true), Description("Adds new recipes, or replaces existing ones when their id is given.")]
    public RecipesSaved SaveRecipes(IReadOnlyList<RecipeInput> recipes) => Guard(() =>
    {
        List<Recipe> saved = [];
        var next = store.Apply(s => new() { Recipes = saved = [.. recipes.Select(r => ToRecipe(s, r))] });
        return new RecipesSaved([.. saved.Select(r => new RecipeSummary(r.Id, r.Name, r.Portions, r.Minutes, r.KcalPerPortion))],
            [.. Ingredients.Of(next, saved.SelectMany(r => r.Ingredients)).Where(i => !i.IsClear).Select(IngredientView.Of)]);
    });

    [McpServerTool(Name = "archive_recipe", Destructive = true), Description("Takes a recipe off the recipe list. Plans that use it keep it.")]
    public string ArchiveRecipe([Description("Name or id.")] string recipe) => Guard(() =>
    {
        var name = "";
        store.Apply(s =>
        {
            var r = Find(s.Recipes, recipe);
            name = r.Name;
            return new() { Recipes = [r with { Archived = true }] };
        });
        return $"{name} is off the list.";
    });

    [McpServerTool(Name = "get_plan", ReadOnly = true), Description("Returns the cooking sessions, meals and shopping days in a range of dates, the problems in it, and what is at home.")]
    public PlanView GetPlan(DateOnly from, DateOnly to) => View(store.State, from, to);

    [McpServerTool(Name = "save_plan", Destructive = true), Description("Ask the user whether the amounts at home are right before you plan meals. Replaces everything planned from one date to another, both included: cooking sessions, meals and shopping days. Anything in the range that you leave out is removed. New recipes can be saved in the same call. Saved completely or not at all.")]
    public PlanView SavePlan(DateOnly from, DateOnly to, IReadOnlyList<CookingInput> cookings, IReadOnlyList<MealInput> meals, IReadOnlyList<DateOnly> shoppingDays, IReadOnlyList<RecipeInput>? newRecipes = null) => Guard(() =>
    {
        bool In(DateOnly d) => d >= from && d <= to;
        if (to < from) throw new PlanException("The range ends before it starts.");
        if (cookings.Select(c => c.Date).Concat(meals.Select(m => m.Date)).Concat(shoppingDays).Any(d => !In(d)))
            throw new PlanException($"Everything must be between {from:yyyy-MM-dd} and {to:yyyy-MM-dd}.");
        var next = store.Apply(s =>
        {
            List<Recipe> recipes = [.. (newRecipes ?? []).Select(r => ToRecipe(s, r))];
            List<Recipe> all = [.. s.Recipes.Where(r => recipes.All(n => n.Id != r.Id)), .. recipes];
            var keys = new Dictionary<string, CookItem>(StringComparer.OrdinalIgnoreCase);
            List<Cooking> newCookings = [.. cookings.Select(c => ToCooking(s, all, c, keys))];
            var keep = newCookings.Select(c => c.Id).ToHashSet();
            var items = s.Cookings.Where(c => !In(c.Date) && !keep.Contains(c.Id)).Concat(newCookings).SelectMany(c => c.Items).ToList();
            List<Meal> newMeals = [.. meals.Select(m => new Meal
            {
                Id = s.Meals.FirstOrDefault(o => o.Date == m.Date && o.Slot == m.Slot)?.Id ?? Guid.CreateVersion7(),
                Date = m.Date, Slot = m.Slot, Parts = [.. m.Parts.Select(p => ToPart(all, items, keys, p))],
            })];
            var mealIds = newMeals.Select(m => m.Id).ToHashSet();
            var days = shoppingDays.Distinct().ToList();
            return new()
            {
                Recipes = recipes,
                Cookings = newCookings,
                Meals = newMeals,
                // A shopping day that stays keeps its ticks and manual edits.
                ShoppingDays = [.. days.Where(d => s.ShoppingDays.All(o => o.Date != d)).Select(d => new ShoppingDay(Guid.CreateVersion7(), d))],
                DeleteCookings = [.. s.Cookings.Where(c => In(c.Date) && !keep.Contains(c.Id)).Select(c => c.Id)],
                DeleteMeals = [.. s.Meals.Where(m => In(m.Date) && !mealIds.Contains(m.Id)).Select(m => m.Id)],
                DeleteShoppingDays = [.. s.ShoppingDays.Where(d => In(d.Date) && !days.Contains(d.Date)).Select(d => d.Id)],
            };
        });
        return View(next, from, to);
    });

    [McpServerTool(Name = "save_cooking", Destructive = true), Description("Adds one cooking session, or changes the one whose id is given. Pass the ids of its existing items to keep their meals linked.")]
    public PlanView SaveCooking(CookingInput cooking) => Guard(() =>
        View(store.Apply(s => new() { Cookings = [ToCooking(s, s.Recipes, cooking, [])] }), cooking.Date, cooking.Date.AddDays(7)));

    [McpServerTool(Name = "move_cooking", Destructive = true), Description("Moves a cooking session to another day. Its meals stay where they are; the problems returned show which ones no longer have food.")]
    public PlanView MoveCooking(Guid id, DateOnly to) => Guard(() =>
    {
        var from = to;
        var next = store.Apply(s =>
        {
            var c = s.Cookings.FirstOrDefault(c => c.Id == id) ?? throw new PlanException("There is no cooking session with that id.");
            from = c.Date;
            return new() { Cookings = [c with { Date = to }] };
        });
        return View(next, from < to ? from : to, (from < to ? to : from).AddDays(7));
    });

    [McpServerTool(Name = "delete_cooking", Destructive = true), Description("Deletes a cooking session. Its meals stay on the plan, without food.")]
    public string DeleteCooking(Guid id) => Guard(() =>
    {
        store.Apply(s => s.Cookings.Any(c => c.Id == id) ? new() { DeleteCookings = [id] } : throw new PlanException("There is no cooking session with that id."));
        return "Deleted.";
    });

    [McpServerTool(Name = "set_meal", Destructive = true), Description("Replaces one meal. An empty list of parts clears it.")]
    public PlanView SetMeal(MealInput meal) => Guard(() =>
    {
        var next = store.Apply(s =>
        {
            var old = s.Meals.FirstOrDefault(m => m.Date == meal.Date && m.Slot == meal.Slot);
            if (meal.Parts.Count == 0) return new() { DeleteMeals = old is null ? [] : [old.Id] };
            var items = s.Cookings.SelectMany(c => c.Items).ToList();
            return new() { Meals = [new() { Id = old?.Id ?? Guid.CreateVersion7(), Date = meal.Date, Slot = meal.Slot, Parts = [.. meal.Parts.Select(p => ToPart(s.Recipes, items, [], p))] }] };
        });
        return View(next, meal.Date, meal.Date);
    });

    [McpServerTool(Name = "set_shopping_day", Destructive = true), Description("Makes a date a shopping day, or stops it being one. Stopping removes the ticks and manual items on its list.")]
    public string SetShoppingDay(DateOnly date, bool shopping) => Guard(() =>
    {
        store.Apply(s => (s.ShoppingDays.FirstOrDefault(d => d.Date == date), shopping) switch
        {
            (null, true) => new() { ShoppingDays = [new(Guid.CreateVersion7(), date)] },
            ({ } day, false) => new() { DeleteShoppingDays = [day.Id] },
            _ => new(),
        });
        return shopping ? $"{date:yyyy-MM-dd} is a shopping day." : $"{date:yyyy-MM-dd} is not a shopping day.";
    });

    [McpServerTool(Name = "get_shopping_list", ReadOnly = true), Description("Returns the list for a shopping day.")]
    public ShoppingView GetShoppingList(DateOnly date) => Guard(() => List(store.State, Day(store.State, date)));

    [McpServerTool(Name = "add_to_shopping_list", Destructive = false), Description("Adds things that are not part of any meal, such as dish soap.")]
    public ShoppingView AddToShoppingList(DateOnly date, IReadOnlyList<string> items) => Guard(() =>
    {
        var day = Day(store.State, date);
        return List(store.ApplyMarks([.. items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => Shopping.AddManual(day, i, Home.Now(store.State)))]), day);
    });

    [McpServerTool(Name = "get_at_home", ReadOnly = true), Description("Returns what is at home now: an estimate from the last count, the ticks on the shopping lists and the plan.")]
    public IReadOnlyList<HomeView> GetAtHome() => AtHome(store.State, Home.Now(store.State).DateTime);

    [McpServerTool(Name = "set_at_home", Destructive = true), Description("Saves what the user says they have. Each amount replaces the estimate for that ingredient; all others stay as they are. Returns everything that is at home. Do not take off what the plan uses, that happens by itself.")]
    public IReadOnlyList<HomeView> SetAtHome(IReadOnlyList<HomeInput> items) => Guard(() =>
    {
        var next = store.Apply(s => new()
        {
            Home = [.. items.Select(i => Home.Count(s, i.Name, i.Amount == 0 ? [] : [new(i.Amount, i.Amount is null ? "" : i.Unit ?? "")], Home.Now(s)))],
        });
        return AtHome(next, Home.Now(next).DateTime);
    });

    static IReadOnlyList<HomeView> AtHome(PlanState s, DateTime time) => [.. new Home(s).At(time).Select(h => new HomeView(h.Name, h.Text, h.Since))];

    [McpServerTool(Name = "get_ingredients", ReadOnly = true), Description("Lists every ingredient in the recipes and the plan by name, how it is sold, and whether it is never bought. Look here before writing a recipe, to use the names that are already there.")]
    public IReadOnlyList<IngredientView> GetIngredients([Description("Only those that still have something to do.")] bool onlyToDo = false) =>
        [.. Ingredients.Used(store.State).Where(i => !onlyToDo || !i.IsClear).Select(IngredientView.Of)];

    [McpServerTool(Name = "set_ingredients", Destructive = true), Description("Saves how ingredients are sold in shops, or marks them as never bought. Applies to every recipe that uses the name. Returns what still has something to do.")]
    public IngredientsSaved SetIngredients(
        IReadOnlyList<IngredientShopInput> ingredients,
        [Description("Sizes the user set in the app are kept, unless this is true. Only when the user asks for it.")] bool replaceUserSizes = false) => Guard(() =>
    {
        List<string> kept = [];
        var next = store.Apply(s =>
        {
            kept = [.. ingredients.Where(i => HasShop(i) && !replaceUserSizes && s.ShopItem(i.Name) is { ByHand: true }).Select(i => i.Name)];
            return new()
            {
                DontBuy = [.. ingredients.Where(i => i.DontBuy is true).Select(i => i.Name)],
                BuyAgain = [.. ingredients.Where(i => i.DontBuy is false).Select(i => i.Name)],
                ShopItems = [.. ingredients.Where(i => HasShop(i) && !kept.Contains(i.Name)).Select(i => new ShopItem
                {
                    Name = i.Name, Unit = i.SoldIn ?? "", Sizes = i.Sizes ?? [],
                    Measures = [.. (i.Measures ?? []).Select(m => new Measure { Unit = m.Unit, Amount = m.Amount, In = m.In })],
                })],
            };
        });
        var names = ingredients.Select(i => i.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new IngredientsSaved(kept, [.. Ingredients.Used(next).Where(i => !i.IsClear && names.Contains(i.Name)).Select(IngredientView.Of)]);
    });

    static bool HasShop(IngredientShopInput i) => i.SoldIn is not null || i.Sizes is { Count: > 0 };

    static ShoppingDay Day(PlanState s, DateOnly date) => s.ShoppingDays.FirstOrDefault(d => d.Date == date) ?? throw new PlanException($"{date:yyyy-MM-dd} is not a shopping day.");

    static ShoppingView List(PlanState s, ShoppingDay day) =>
        new(day.Date, Shopping.NextShop(s, day), [.. Shopping.List(s, day).Where(l => !l.AtHome).Select(l => new ShoppingItemView(l.Name, l.Text, l.Exact == "" ? null : l.Exact, l.Why, l.Checked))],
            [.. Shopping.List(s, day).Where(l => l.AtHome).Select(l => new HomeCoverView(l.Name, l.Home, l.Exact == "" ? null : l.Exact, l.Why))]);

    static PlanView View(PlanState s, DateOnly from, DateOnly to)
    {
        bool In(DateOnly d) => d >= from && d <= to;
        return new(from, to,
            [.. s.Cookings.Where(c => In(c.Date)).OrderBy(c => c.Date)],
            [.. s.Meals.Where(m => In(m.Date)).OrderBy(m => m.Date).ThenBy(m => m.Slot)],
            [.. s.ShoppingDays.Select(d => d.Date).Where(In).Order()],
            [.. PlanCheck.Problems(s).Where(p => In(p.Date)).Select(p => new ProblemView(p.Date, p.Slot, p.Text))],
            [.. Ingredients.Used(s, from, to).Where(i => !i.IsClear).Select(IngredientView.Of)],
            AtHome(s, new[] { Home.Now(s).DateTime, from.ToDateTime(default) }.Max()));
    }

    static Recipe ToRecipe(PlanState s, RecipeInput r)
    {
        if (r.Id is { } id && s.Recipe(id) is null) throw new PlanException($"{r.Name}: there is no recipe with that id.");
        if (r.Id is null && s.Recipes.Any(o => !o.Archived && Named(o, r.Name)))
            throw new PlanException($"There is already a recipe called {r.Name}. Give its id to replace it, or leave it out to use it as it is.");
        return new()
        {
            Id = r.Id ?? Guid.CreateVersion7(), Name = r.Name.Trim(), Portions = r.Portions, Minutes = r.Minutes, KcalPerPortion = r.KcalPerPortion,
            Ingredients = [.. r.Ingredients.Select(i => new Ingredient(i.Name.Trim(), i.Amount, i.Unit?.Trim() ?? ""))], Steps = r.Steps, Notes = r.Notes ?? "",
        };
    }

    static Cooking ToCooking(PlanState s, IReadOnlyList<Recipe> recipes, CookingInput c, Dictionary<string, CookItem> keys)
    {
        if (c.Id is { } id && s.Cookings.All(o => o.Id != id)) throw new PlanException("There is no cooking session with that id.");
        List<CookItem> items = [];
        foreach (var i in c.Items)
        {
            var recipe = i.Recipe is null ? null : Find(recipes, i.Recipe);
            var item = new CookItem
            {
                Id = i.Id ?? Guid.CreateVersion7(), RecipeId = recipe?.Id, Portions = i.Portions,
                Name = recipe?.Name ?? i.Name?.Trim() ?? throw new PlanException("A cooked item needs a recipe or a name."),
                AmountPerPortion = recipe is null ? i.AmountPerPortion : null, Unit = recipe is null ? i.Unit?.Trim() ?? "" : "",
            };
            if (i.Key is not null && !keys.TryAdd(i.Key, item)) throw new PlanException($"The key {i.Key} is used twice.");
            items.Add(item);
        }
        return new() { Id = c.Id ?? Guid.CreateVersion7(), Date = c.Date, ReadyBy = c.ReadyBy, Minutes = c.Minutes, Items = items };
    }

    static MealPart ToPart(IReadOnlyList<Recipe> recipes, IReadOnlyList<CookItem> items, Dictionary<string, CookItem> keys, MealPartInput p)
    {
        switch (p.Kind)
        {
            case PartKind.Cooked:
                var item = keys.GetValueOrDefault(p.Cooked ?? "") ?? items.FirstOrDefault(i => i.Id.ToString().Equals(p.Cooked, StringComparison.OrdinalIgnoreCase))
                    ?? throw new PlanException($"No cooked item has the key or id '{p.Cooked}'.");
                return new() { Kind = p.Kind, Name = item.Name, CookItemId = item.Id, RecipeId = item.RecipeId, Portions = p.Portions };
            case PartKind.Quick:
                var recipe = Find(recipes, p.Recipe ?? "");
                return new() { Kind = p.Kind, Name = recipe.Name, RecipeId = recipe.Id, Portions = p.Portions };
            default:
                return new() { Kind = p.Kind, Name = p.Name?.Trim() ?? "", Amount = p.Kind == PartKind.Item ? p.Amount : null, Unit = p.Unit?.Trim() ?? "" };
        }
    }

    static bool Named(Recipe r, string name) => r.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase);

    static Recipe Find(IReadOnlyList<Recipe> recipes, string nameOrId) =>
        (Guid.TryParse(nameOrId, out var id) ? recipes.FirstOrDefault(r => r.Id == id) : recipes.FirstOrDefault(r => !r.Archived && Named(r, nameOrId)))
        ?? throw new PlanException($"There is no recipe called '{nameOrId}'.");

    /// <summary>Lets Claude read what was wrong. Other exceptions stay hidden.</summary>
    static T Guard<T>(Func<T> action)
    {
        try { return action(); }
        catch (PlanException e) { throw new McpException(e.Message); }
    }
}
