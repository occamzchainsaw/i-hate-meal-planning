using System.ComponentModel;
using MealPlanning.Core;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace MealPlanning.Server;

public sealed record IngredientInput(string Name, [property: Description("Leave out for things like salt.")] decimal? Amount = null, [property: Description("g, kg, ml, l, tbsp, tsp, or empty for a count.")] string? Unit = null);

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
public sealed record PlanView(DateOnly From, DateOnly To, IReadOnlyList<Cooking> Cookings, IReadOnlyList<Meal> Meals, IReadOnlyList<DateOnly> ShoppingDays, IReadOnlyList<ProblemView> Problems);
public sealed record ProblemView(DateOnly Date, MealSlot? Slot, string Problem);
public sealed record ShoppingView(DateOnly Date, DateOnly? NextShoppingDay, IReadOnlyList<ShoppingItemView> Items, [property: Description("Never put on any list.")] IReadOnlyList<string> DontBuy);
public sealed record ShoppingItemView(string Name, string Amount, string For, bool InBasket);

[McpServerToolType]
public sealed class McpTools(Store store)
{
    public const string Instructions = """
        A meal planner in which cooking and eating are planned separately. A cooking session on one day makes portions,
        and meals on that day or later use them up. Quick recipes are made when they are eaten. Shopping days are part of
        the plan: each list is worked out from the plan and covers everything until the next shopping day, so never add
        recipe ingredients to a list by hand.
        To plan a week, call get_recipes and get_plan, then save the whole week with one save_plan call. It is saved completely
        or not at all. Read the problems it returns: they show meals without food and portions without a meal.
        Ingredients that are never bought, such as water, are marked with set_dont_buy and stay in the recipes.
        Give the same ingredient the same name everywhere, so the shopping list can add the amounts up.
        """;

    [McpServerTool(Name = "get_recipes", ReadOnly = true), Description("Lists the stored recipes, without ingredients or steps.")]
    public IReadOnlyList<RecipeSummary> GetRecipes([Description("Only recipes whose name contains this.")] string? search = null) =>
        [.. store.State.Recipes.Where(r => !r.Archived && (search is null || r.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(r => r.Name).Select(r => new RecipeSummary(r.Id, r.Name, r.Portions, r.Minutes, r.KcalPerPortion))];

    [McpServerTool(Name = "get_recipe", ReadOnly = true), Description("Returns one recipe with its ingredients and steps.")]
    public Recipe GetRecipe([Description("Name or id.")] string recipe) => Guard(() => Find(store.State.Recipes, recipe));

    [McpServerTool(Name = "save_recipes", Destructive = true), Description("Adds new recipes, or replaces existing ones when their id is given.")]
    public IReadOnlyList<RecipeSummary> SaveRecipes(IReadOnlyList<RecipeInput> recipes) => Guard(() =>
    {
        List<Recipe> saved = [];
        store.Apply(s => new() { Recipes = saved = [.. recipes.Select(r => ToRecipe(s, r))] });
        return saved.Select(r => new RecipeSummary(r.Id, r.Name, r.Portions, r.Minutes, r.KcalPerPortion)).ToList();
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

    [McpServerTool(Name = "get_plan", ReadOnly = true), Description("Returns the cooking sessions, meals and shopping days in a range of dates, and the problems in it.")]
    public PlanView GetPlan(DateOnly from, DateOnly to) => View(store.State, from, to);

    [McpServerTool(Name = "save_plan", Destructive = true), Description("Replaces everything planned from one date to another, both included: cooking sessions, meals and shopping days. Anything in the range that you leave out is removed. New recipes can be saved in the same call. Saved completely or not at all.")]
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
        return List(store.ApplyMarks([.. items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => Shopping.AddManual(day, i, DateTimeOffset.UtcNow))]), day);
    });

    [McpServerTool(Name = "set_dont_buy", Destructive = false), Description("Marks ingredients that are never bought, such as water, or takes the mark off. They stay in the recipes but are left off every shopping list. Returns everything that is marked.")]
    public IReadOnlyList<string> SetDontBuy(
        [Description("Ingredient names exactly as written in the recipes. Upper and lower case do not matter. 'Water' does not cover 'water or stock'.")] IReadOnlyList<string> names,
        [Description("False puts them back on the shopping lists.")] bool dontBuy = true) =>
        Guard(() => store.Apply(_ => dontBuy ? new() { DontBuy = names } : new() { BuyAgain = names }).DontBuy);

    static ShoppingDay Day(PlanState s, DateOnly date) => s.ShoppingDays.FirstOrDefault(d => d.Date == date) ?? throw new PlanException($"{date:yyyy-MM-dd} is not a shopping day.");

    static ShoppingView List(PlanState s, ShoppingDay day) =>
        new(day.Date, Shopping.NextShop(s, day), [.. Shopping.List(s, day).Select(l => new ShoppingItemView(l.Name, Amounts.Format(l.Amount, l.Unit), l.Why, l.Checked))], s.DontBuy);

    static PlanView View(PlanState s, DateOnly from, DateOnly to)
    {
        bool In(DateOnly d) => d >= from && d <= to;
        return new(from, to,
            [.. s.Cookings.Where(c => In(c.Date)).OrderBy(c => c.Date)],
            [.. s.Meals.Where(m => In(m.Date)).OrderBy(m => m.Date).ThenBy(m => m.Slot)],
            [.. s.ShoppingDays.Select(d => d.Date).Where(In).Order()],
            [.. PlanCheck.Problems(s).Where(p => In(p.Date)).Select(p => new ProblemView(p.Date, p.Slot, p.Text))]);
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
