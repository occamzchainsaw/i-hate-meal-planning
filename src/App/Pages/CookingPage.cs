using Avalonia.Controls;
using MealPlanning.Core;

namespace MealPlanning.App.Pages;

/// <summary>One cooking session: what is made, how many portions, and which meals they are for.</summary>
sealed class CookingPage : Page
{
    readonly Guid _id;
    readonly DateOnly _date;

    public CookingPage(Cooking cooking) => (_id, _date) = (cooking.Id, cooking.Date);
    /// <summary>A new session. It is saved when something is added to it.</summary>
    public CookingPage(DateOnly date) => (_id, _date) = (Guid.CreateVersion7(), date);

    Cooking? Existing => Plan.Cookings.FirstOrDefault(c => c.Id == _id);

    public override string Title => $"Cook, {Ui.Day(Existing?.Date ?? _date)}";
    public override string Subtitle => Existing is { } c ? Ui.Join(Ui.Minutes(TotalMinutes(Plan, c)), $"ready by {c.ReadyBy.Lower()}") : "";

    /// <summary>The time set for the session, or the recipes' times added up.</summary>
    public static int? TotalMinutes(PlanState plan, Cooking c)
    {
        if (c.Minutes is not null) return c.Minutes;
        var sum = c.Items.Sum(i => plan.Recipe(i.RecipeId)?.Minutes ?? 0);
        return sum == 0 ? null : sum;
    }

    public static string Uses(PlanState plan, CookItem item)
    {
        var uses = PlanCheck.UsesOf(plan, item.Id);
        return uses.Count == 0 ? "No meals yet." : "For " + string.Join(", ", uses.Select(u => $"{u.Meal.Date:ddd} {u.Meal.Slot.Lower()}")) + ".";
    }

    void Change(Func<Cooking, Cooking> change, Action? then = null) =>
        Save(s => new() { Cookings = [change(s.Cookings.FirstOrDefault(c => c.Id == _id) ?? new Cooking { Id = _id, Date = _date })] }, then);

    void ChangeItem(Guid id, Func<CookItem, CookItem> change) =>
        Change(c => c with { Items = [.. c.Items.Select(i => i.Id == id ? change(i) : i)] });

    public override Control Body()
    {
        var page = Ui.Column(12);
        var c = Existing;
        foreach (var i in c?.Items ?? []) page.Children.Add(ItemCard(i));
        if (c is null) page.Children.Add(Ui.Text("Nothing to cook yet.", color: Ui.Muted));
        page.Children.Add(Ui.Secondary("Add a recipe", () => Open(new RecipesPage(r => AddItem(new() { Id = Guid.CreateVersion7(), RecipeId = r.Id, Name = r.Name, Portions = r.Portions })))));
        page.Children.Add(Ui.Secondary("Add something without a recipe", () => Open(new PlainItemPage(AddItem))));
        if (c is not null)
        {
            page.Children.Add(Ui.Heading("Ready by"));
            page.Children.Add(Ui.Even(8, new[] { MealSlot.Breakfast, MealSlot.Lunch, MealSlot.Dinner }.Select(s => Ui.Choice(s.ToString(), c.ReadyBy == s, () => Change(x => x with { ReadyBy = s })))));
            page.Children.Add(Ui.Small($"Meals from {c.ReadyBy.Lower()} on that day can use this food."));
        }
        return page;
    }

    public override Control? Bar() => Existing is not { } c ? null : Ui.Even(8,
        Ui.Confirm("Delete", "Really delete?", () => Save(_ => new() { DeleteCookings = [_id] }, Close)),
        Ui.Primary("Move to another day", () => Open(new MovePage(c.Id))));

    void AddItem(CookItem item) => Change(c => c with { Items = [.. c.Items, item] });

    Control ItemCard(CookItem i)
    {
        Control name = i.RecipeId is { } r ? Ui.Link(i.Name, () => Open(new RecipePage(r, i.Portions)), $"Open the recipe for {i.Name}") : Ui.Heading(i.Name);
        if (name is Button b) b.Padding = new(0, 9);
        var card = Ui.Column(6, Ui.Fill(name, Ui.Stepper(i.Name, i.Portions, n => ChangeItem(i.Id, x => x with { Portions = n }))));
        if (i.RecipeId is null && i.AmountPerPortion is not null) card.Children.Add(Ui.Small($"{Amounts.Format(i.AmountPerPortion * i.Portions, i.Unit)} in all, {Amounts.Format(i.AmountPerPortion, i.Unit)} a portion"));
        card.Children.Add(Ui.Text(Uses(Plan, i), 14, Ui.Muted));
        var left = PlanCheck.Unassigned(Plan, i);
        if (left != 0) card.Children.Add(Ui.Warning(left > 0 ? $"{Ui.Portions(left)} without a meal" : left == -1 ? "1 portion too few for its meals" : $"{-left} portions too few for its meals"));
        var meals = Ui.Link("Choose meals", () => Open(new AssignPage(i.Id)), $"Choose meals for {i.Name}");
        meals.Padding = new(0, 9);
        var remove = Ui.Link("Remove", () => Change(c => c with { Items = [.. c.Items.Where(x => x.Id != i.Id)] }), $"Remove {i.Name}");
        card.Children.Add(Ui.Fill(meals, remove));
        return Ui.Card(card);
    }
}

/// <summary>Adds something cooked without a stored recipe, such as rice.</summary>
sealed class PlainItemPage(Action<CookItem> add) : Page
{
    readonly TextBox _name = Ui.Input("Name", example: "Rice"), _amount = Ui.Input("Amount for one portion, for the shopping list", example: "60 g");
    int _portions = 1;
    string? _error;

    public override string Title => "Add without a recipe";
    public override bool Typing => true;

    public override Control Body()
    {
        Detach(_name, _amount);
        return Ui.Column(12, Ui.Labelled("Name", _name), Ui.Labelled("Amount for one portion, for the shopping list", _amount),
            Ui.Fill(Ui.Text("Portions"), Ui.Stepper("this", _portions, n => { _portions = n; Redraw(); })), _error is null ? null : Ui.Warning(_error));
    }

    public override Control Bar() => Ui.Primary("Add", () =>
    {
        var name = _name.Text?.Trim() ?? "";
        // The same reading as for ingredients: "60 g" needs a name behind it.
        var amount = string.IsNullOrWhiteSpace(_amount.Text) ? null : IngredientLine.Parse(_amount.Text + " x");
        if (name == "") _error = "Give it a name.";
        else if (amount is { Amount: null }) _error = "The amount should be a number, such as 60 g.";
        else
        {
            Close();
            add(new() { Id = Guid.CreateVersion7(), Name = name, Portions = _portions, AmountPerPortion = amount?.Amount, Unit = amount?.Unit ?? "" });
            return;
        }
        Redraw();
    });

    /// <summary>Lets a text box that keeps its text be put into a newly drawn page.</summary>
    public static void Detach(params Control[] controls)
    {
        foreach (var c in controls) (c.Parent as Panel)?.Children.Remove(c);
    }
}

/// <summary>Picks the meals that eat a cooked item.</summary>
sealed class AssignPage(Guid itemId) : Page
{
    public override string Title => "Choose meals";
    public override string Subtitle => Find() is { } f ? $"{f.Item.Name}, {Ui.Portions(f.Item.Portions)}" : "";

    (Cooking Cooking, CookItem Item)? Find()
    {
        foreach (var c in Plan.Cookings) if (c.Items.FirstOrDefault(i => i.Id == itemId) is { } i) return (c, i);
        return null;
    }

    public override Control Body()
    {
        if (Find() is not { } f) return Gone();
        var left = PlanCheck.Unassigned(Plan, f.Item);
        var page = Ui.Column(12, left == 0 ? Ui.Text("Every portion has a meal.", color: Ui.Muted) : Ui.Warning(left > 0 ? $"{Ui.Portions(left)} left to assign" : $"{Ui.Portions(-left)} too few"));
        for (var n = 0; n < 8; n++)
        {
            var day = f.Cooking.Date.AddDays(n);
            page.Children.Add(Ui.Column(4, Ui.Text(Ui.Day(day), weight: Avalonia.Media.FontWeight.SemiBold), Ui.Even(6, Enum.GetValues<MealSlot>().Select(slot =>
            {
                var meal = Plan.Meals.FirstOrDefault(m => m.Date == day && m.Slot == slot);
                var on = meal?.Parts.Any(p => p.CookItemId == itemId) ?? false;
                var b = Ui.Choice(slot.ToString(), on, () => Toggle(f.Item, day, slot));
                ((TextBlock)b.Content!).FontSize = 13;
                b.IsEnabled = on || PlanCheck.IsReady(f.Cooking, day, slot);
                return b;
            }))));
        }
        return page;
    }

    void Toggle(CookItem item, DateOnly day, MealSlot slot) => Save(s =>
    {
        var meal = s.Meals.FirstOrDefault(m => m.Date == day && m.Slot == slot) ?? new Meal { Id = Guid.CreateVersion7(), Date = day, Slot = slot };
        List<MealPart> parts = meal.Parts.Any(p => p.CookItemId == item.Id) ? [.. meal.Parts.Where(p => p.CookItemId != item.Id)] : [.. meal.Parts, MealPage.Eat(item)];
        return parts.Count == 0 ? new() { DeleteMeals = [meal.Id] } : new() { Meals = [meal with { Parts = parts }] };
    });
}

/// <summary>Moves a session, showing first which meals would lose their food.</summary>
sealed class MovePage(Guid cookingId) : Page
{
    DateOnly? _to;

    Cooking? Cooking => Plan.Cookings.FirstOrDefault(c => c.Id == cookingId);
    public override string Title => "Move cooking";
    public override string Subtitle => Cooking is { } c ? $"Now on {Ui.Day(c.Date)}" : "";

    public override Control Body()
    {
        if (Cooking is not { } c) return Gone();
        var page = Ui.Column(12, Ui.Heading("Move to"));
        foreach (var row in Enumerable.Range(-4, 12).Select(c.Date.AddDays).Where(d => d != c.Date && (c.Date < Today || d >= Today)).Chunk(4))
        {
            var buttons = row.Select(d => (Control)Ui.Choice($"{d:ddd d}", d == _to, () => { _to = d; Redraw(); })).ToList();
            while (buttons.Count < 4) buttons.Add(new Panel());
            page.Children.Add(Ui.Even(8, buttons));
        }
        if (_to is not { } to) return page;

        var impact = PlanCheck.Move(Plan, c.Id, to);
        if (impact.ShoppingAfterCooking is { } shop) page.Children.Add(Ui.Warning($"You would cook before shopping, which is on {Ui.Day(shop)}."));
        if (impact.Meals.Count == 0)
        {
            if (impact.ShoppingAfterCooking is null) page.Children.Add(Ui.Text("Every meal still works.", color: Ui.Muted));
            return page;
        }
        page.Children.Add(Ui.Heading(impact.Meals.Count == 1 ? "1 meal comes before the food is cooked" : "These meals come before the food is cooked"));
        foreach (var p in impact.Meals) page.Children.Add(Ui.Warning($"{p.Date:ddd} {p.Slot!.Value.Lower()}: {Plan.Cookings.SelectMany(x => x.Items).First(i => i.Id == p.CookItemId).Name}"));
        page.Children.Add(Ui.Text("They stay on the plan, marked as having no food, until you change them.", color: Ui.Muted));
        return page;
    }

    public override Control? Bar()
    {
        if (Cooking is not { } c) return null;
        var move = Ui.Primary("Move", () => Save(s => new() { Cookings = [s.Cookings.First(x => x.Id == cookingId) with { Date = _to!.Value }] }, Close));
        move.IsEnabled = _to is not null;
        return Ui.Even(8, Ui.Secondary("Cancel", Close), move);
    }
}
