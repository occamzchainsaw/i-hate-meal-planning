using Avalonia.Controls;
using MealPlanning.Core;

namespace MealPlanning.App.Pages;

/// <summary>What is eaten at one meal.</summary>
sealed class MealPage(DateOnly date, MealSlot slot) : Page
{
    enum Form { None, Item, Text }

    readonly TextBox _name = Ui.Input("Name", example: "Bread"), _amount = Ui.Input("Amount", example: "80 g"), _text = Ui.Input("Text", example: "Eating out");
    Form _form;
    string? _error;

    public override string Title => $"{slot}, {Ui.Day(date)}";
    public override bool Typing => _form != Form.None;

    Meal? Meal => Plan.Meals.FirstOrDefault(m => m.Date == date && m.Slot == slot);

    public static MealPart Eat(CookItem i) => new() { Kind = PartKind.Cooked, Name = i.Name, CookItemId = i.Id, RecipeId = i.RecipeId };

    void Change(Func<IReadOnlyList<MealPart>, IReadOnlyList<MealPart>> change, Action? then = null) => Save(s =>
    {
        var meal = s.Meals.FirstOrDefault(m => m.Date == date && m.Slot == slot) ?? new Meal { Id = Guid.CreateVersion7(), Date = date, Slot = slot };
        var parts = change(meal.Parts);
        return parts.Count == 0 ? new() { DeleteMeals = [meal.Id] } : new() { Meals = [meal with { Parts = parts }] };
    }, then);

    void Add(MealPart part, Action? then = null) => Change(p => [.. p, part], then);

    public override Control Body()
    {
        var page = Ui.Column(12, Ui.Heading("This meal"));
        var problems = PlanCheck.Problems(Plan).Where(p => p.MealId == Meal?.Id && p.MealId is not null).ToList();
        var parts = Meal?.Parts ?? [];
        if (parts.Count == 0) page.Children.Add(Ui.Text("Nothing planned.", color: Ui.Muted));
        for (var n = 0; n < parts.Count; n++)
        {
            var (part, index) = (parts[n], n);
            Control name = part.RecipeId is { } r && Plan.Recipe(r) is not null ? Ui.Link(part.Name, () => Open(new RecipePage(r, part.Portions)), $"Open the recipe for {part.Name}") : Ui.Text(part.Name, weight: Avalonia.Media.FontWeight.SemiBold);
            if (name is Button b) (b.Padding, b.MinHeight) = (default, 28);
            var info = Ui.Column(0, name);
            if (Describe(part) is { Length: > 0 } sub) info.Children.Add(Ui.Small(sub));
            foreach (var p in problems.Where(p => p.CookItemId == part.CookItemId)) info.Children.Add(Ui.Text(p.Text, 13, Ui.WarnInk, Avalonia.Media.FontWeight.SemiBold));
            info.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
            var remove = Ui.Link("Remove", () => Change(all => [.. all.Where((x, i) => !(i == index && x == part))]), $"Remove {part.Name}");
            page.Children.Add(Ui.Card(part.Kind is PartKind.Cooked or PartKind.Quick
                ? Ui.Column(4, Ui.Fill(info, remove), Ui.Fill(Ui.Text("Portions", 14, Ui.Muted), Ui.Stepper(part.Name, part.Portions, v => Change(all => [.. all.Select((x, i) => i == index && x == part ? x with { Portions = v } : x)]))))
                : Ui.Fill(info, remove), new(14, 8, 4, 8)));
        }

        page.Children.Add(Ui.Heading("Cooked and without a meal"));
        var left = Plan.Cookings.Where(c => c.Date >= date.AddDays(-14) && PlanCheck.IsReady(c, date, slot)).OrderBy(c => c.Date)
            .SelectMany(c => c.Items.Select(i => (Cooking: c, Item: i, Left: PlanCheck.Unassigned(Plan, i))))
            .Where(x => x.Left > 0 && parts.All(p => p.CookItemId != x.Item.Id)).ToList();
        if (left.Count == 0) page.Children.Add(Ui.Text("Nothing.", color: Ui.Muted));
        foreach (var (cooking, item, n) in left)
            page.Children.Add(Ui.Card(Ui.Fill(Ui.Column(0, Ui.Text(item.Name, weight: Avalonia.Media.FontWeight.SemiBold), Ui.Small($"{Ui.Portions(n)}, cooked {cooking.Date:ddd}")), Ui.Link("Add", () => Add(Eat(item)), $"Add {item.Name}")), new(14, 8, 4, 8)));

        page.Children.Add(Ui.Heading("Add something else"));
        page.Children.Add(_form switch
        {
            Form.Item => ItemForm(),
            Form.Text => TextForm(),
            _ => Ui.Rows([
                Option("Quick recipe", "Made when you eat it, such as wraps", () => Open(new RecipesPage(r => Add(new() { Kind = PartKind.Quick, Name = r.Name, RecipeId = r.Id })))),
                Option("Item with an amount", "80 g bread. Goes on the shopping list", () => Show(Form.Item)),
                Option("Text", "Eating out. Not on the shopping list", () => Show(Form.Text)),
            ]),
        });
        return page;
    }

    static Button Option(string name, string what, Action click) => Ui.Plain(Ui.Column(0, Ui.Text(name, weight: Avalonia.Media.FontWeight.SemiBold), Ui.Small(what)), click, name);

    void Show(Form form)
    {
        (_form, _error) = (form, null);
        Redraw();
    }

    Control ItemForm()
    {
        PlainItemPage.Detach(_name, _amount);
        return Ui.Column(8, Ui.Labelled("Name", _name), Ui.Labelled("Amount", _amount), _error is null ? null : Ui.Warning(_error), Buttons(() =>
        {
            var amount = string.IsNullOrWhiteSpace(_amount.Text) ? null : IngredientLine.Parse(_amount.Text + " x");
            if (string.IsNullOrWhiteSpace(_name.Text)) _error = "Give it a name.";
            else if (amount is { Amount: null }) _error = "The amount should be a number, such as 80 g.";
            else
            {
                Add(new() { Kind = PartKind.Item, Name = _name.Text.Trim(), Amount = amount?.Amount, Unit = amount?.Unit ?? "" }, () => { _name.Text = _amount.Text = ""; Show(Form.None); });
                return;
            }
            Redraw();
        }));
    }

    Control TextForm()
    {
        PlainItemPage.Detach(_text);
        return Ui.Column(8, _text, Buttons(() =>
        {
            if (string.IsNullOrWhiteSpace(_text.Text)) return;
            Add(new() { Kind = PartKind.Text, Name = _text.Text.Trim() }, () => { _text.Text = ""; Show(Form.None); });
        }));
    }

    Control Buttons(Action add) => Ui.Even(8, Ui.Secondary("Cancel", () => Show(Form.None)), Ui.Primary("Add", add));

    string Describe(MealPart p) => p.Kind switch
    {
        PartKind.Cooked => Plan.Cookings.FirstOrDefault(c => c.Items.Any(i => i.Id == p.CookItemId)) is { } c ? $"cooked {Ui.Day(c.Date)}" : "",
        PartKind.Quick => "quick recipe",
        PartKind.Item => Amounts.Format(p.Amount, p.Unit),
        _ => "",
    };
}
