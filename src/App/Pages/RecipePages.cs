using Avalonia.Controls;
using Avalonia.Media;
using MealPlanning.Core;

namespace MealPlanning.App.Pages;

/// <summary>The recipe list. With <paramref name="pick"/> it hands a recipe back instead of opening it.</summary>
sealed class RecipesPage(Action<Recipe>? pick) : Page
{
    readonly TextBox _search = Ui.Input("Search", example: "Search");
    readonly StackPanel _list = new() { Spacing = 12 };

    public RecipesPage() : this(null) { }

    public override string Title => pick is null ? "Recipes" : "Choose a recipe";

    public override Control Body()
    {
        PlainItemPage.Detach(_search, _list);
        _search.TextChanged -= Filter;
        _search.TextChanged += Filter;
        Filter(null, null!);
        return Ui.Column(12, _search, _list);
    }

    void Filter(object? sender, TextChangedEventArgs e)
    {
        _list.Children.Clear();
        var words = (_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = Plan.Recipes.Where(r => !r.Archived && words.All(w => r.Name.Contains(w, StringComparison.OrdinalIgnoreCase))).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (found.Count == 0) _list.Children.Add(Ui.Text(words.Length == 0 ? "No recipes yet." : "No recipe with that name.", color: Ui.Muted));
        else _list.Children.Add(Ui.Rows(found.Select(r => Ui.Plain(Ui.Fill(Ui.Text(r.Name, weight: FontWeight.SemiBold), Ui.Small(Ui.Minutes(r.Minutes))), () =>
        {
            if (pick is null) { Open(new RecipePage(r.Id)); return; }
            Close();
            pick(r);
        }, r.Name))));
    }

    public override Control Bar() => Ui.Secondary("New recipe", () => Open(new EditRecipePage(null)));
}

/// <summary>Shows a recipe. Opened from the plan it can switch between the planned portions and one; otherwise 1 to 4 can be chosen.</summary>
sealed class RecipePage(Guid id, int? planned = null) : Page
{
    int _portions = planned ?? 1;

    Recipe? Recipe => Plan.Recipe(id);
    public override string Title => Recipe?.Name ?? "Recipe";
    public override bool KeepsScreenOn => true;
    public override string Subtitle => Recipe is { } r ? Ui.Join(Ui.Minutes(r.Minutes), r.KcalPerPortion is { } k ? $"{k} kcal a portion" : "") : "";

    public override Control Body()
    {
        if (Recipe is not { } r) return Ui.Text("This recipe no longer exists.", color: Ui.Muted);
        Button Pick(string text, int n) => Ui.Choice(text, _portions == n, () => { _portions = n; Redraw(); });
        var page = Ui.Column(12);
        if (planned is null) page.Children.Add(Ui.Column(6, Ui.Text("Portions", weight: FontWeight.SemiBold), Ui.Even(8, Enumerable.Range(1, 4).Select(n => Pick(n.ToString(), n)))));
        else if (planned > 1) page.Children.Add(Ui.Even(8, Pick($"Plan, {planned} portions", planned.Value), Pick("Single portion", 1)));

        page.Children.Add(Ui.Heading("Ingredients"));
        page.Children.Add(r.Ingredients.Count == 0 ? Ui.Text("None written down.", color: Ui.Muted) : Ui.Card(Ui.Column(12, r.Ingredients.Select(i =>
        {
            var amount = Ui.Text(Amounts.Format(i.Amount * _portions / r.Portions, i.Unit), weight: FontWeight.Bold);
            amount.Width = 92;
            DockPanel.SetDock(amount, Dock.Left);
            var row = new DockPanel { HorizontalSpacing = 10 };
            row.Children.AddRange([amount, Ui.Column(0, Ui.Text(i.Name), Plan.IsBought(i.Name) ? null : Ui.Small("Not on the shopping list"))]);
            return row;
        }))));
        if (r.Steps.Count > 0)
        {
            page.Children.Add(Ui.Heading("Steps"));
            page.Children.Add(Ui.Card(Ui.Column(12, r.Steps.Select((s, n) =>
            {
                var number = Ui.Text($"{n + 1}.", color: Ui.Muted);
                number.Width = 24;
                number.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
                DockPanel.SetDock(number, Dock.Left);
                var row = new DockPanel();
                row.Children.AddRange([number, Ui.Text(s)]);
                return row;
            }))));
        }
        if (r.Notes != "")
        {
            page.Children.Add(Ui.Heading("Notes"));
            page.Children.Add(Ui.Card(new NotesText(r.Notes, Shell.OpenLink)));
        }
        return page;
    }

    public override Control? Bar() => Recipe is null || planned is not null ? null : Ui.Secondary("Change recipe", () => Open(new EditRecipePage(id)));
}

sealed class EditRecipePage(Guid? id) : Page
{
    TextBox? _name, _portions, _minutes, _kcal, _ingredients, _steps, _notes;
    string? _error;

    public override string Title => id is null ? "New recipe" : "Change recipe";
    public override bool Typing => true;

    public override Control Body()
    {
        if (_name is null)
        {
            var r = Plan.Recipe(id);
            _name = Ui.Input("Name", r?.Name ?? "");
            _portions = Ui.Input("Portions", (r?.Portions ?? 1).ToString());
            _minutes = Ui.Input("Minutes", r?.Minutes?.ToString() ?? "");
            _kcal = Ui.Input("Kcal a portion", r?.KcalPerPortion?.ToString() ?? "");
            _ingredients = Ui.Input("Ingredients", string.Join('\n', r?.Ingredients.Select(IngredientLine.Format) ?? []), multiline: true, example: "450 g chicken");
            _steps = Ui.Input("Steps", string.Join('\n', r?.Steps ?? []), multiline: true, example: "Fry the onion.");
            _notes = Ui.Input("Notes", r?.Notes ?? "", multiline: true);
            _notes.MinHeight = 80;
        }
        PlainItemPage.Detach(_name, _portions!, _minutes!, _kcal!, _ingredients!, _steps!, _notes!);
        return Ui.Column(12, _error is null ? null : Ui.Warning(_error), Ui.Labelled("Name", _name),
            Ui.Even(8, Ui.Labelled("Portions", _portions!), Ui.Labelled("Minutes", _minutes!), Ui.Labelled("Kcal a portion", _kcal!)),
            Ui.Labelled("Ingredients for all portions, one on each line", _ingredients!), Ui.Labelled("Steps, one on each line", _steps!), Ui.Labelled("Notes", _notes!),
            id is null ? null : Ui.Confirm("Remove from recipes", "Really remove? Plans that use it keep it.", () => Save(s => new() { Recipes = [s.Recipe(id)! with { Archived = true }] }, () => { Close(); Close(); })));
    }

    public override Control Bar() => Ui.Even(8, Ui.Secondary("Cancel", Close), Ui.Primary("Save", Store));

    void Store()
    {
        static bool Whole(TextBox box, out int? value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(box.Text)) return true;
            if (!int.TryParse(box.Text.Trim(), out var n) || n < 0) return false;
            value = n;
            return true;
        }
        static IEnumerable<string> Lines(TextBox box) => (box.Text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l != "");

        var name = _name!.Text?.Trim() ?? "";
        _error = name == "" ? "Give the recipe a name."
            : Plan.Recipes.Any(r => r.Id != id && !r.Archived && r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? "There is already a recipe with that name."
            : null;
        if (!Whole(_portions!, out var portions) || portions is null or 0) _error ??= "Portions should be a whole number.";
        if (!Whole(_minutes!, out var minutes)) _error ??= "Minutes should be a whole number.";
        if (!Whole(_kcal!, out var kcal)) _error ??= "Kcal should be a whole number.";
        if (_error is not null) { Redraw(); return; }

        var units = Plan.Recipe(id)?.Ingredients.Select(i => i.Unit).Where(u => u != "").ToList();
        var recipe = new Recipe
        {
            Id = id ?? Guid.CreateVersion7(), Name = name, Portions = portions!.Value, Minutes = minutes, KcalPerPortion = kcal,
            Ingredients = [.. Lines(_ingredients!).Select(l => IngredientLine.Parse(l, units)!)], Steps = [.. Lines(_steps!)], Notes = _notes!.Text?.Trim() ?? "",
        };
        Save(_ => new() { Recipes = [recipe] }, Close);
    }
}
