using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using MealPlanning.Core;

namespace MealPlanning.App.Pages;

/// <summary>A week of cooking, eating and shopping. A list of days on a phone, a grid on a computer.</summary>
sealed class WeekPage : Page
{
    static readonly MealSlot[] Slots = Enum.GetValues<MealSlot>();

    DateOnly _monday = MondayOf(Today);
    bool _cookingOnly;
    Guid? _selected;

    static DateOnly MondayOf(DateOnly d) => d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
    IEnumerable<DateOnly> Days => Enumerable.Range(0, 7).Select(_monday.AddDays);

    public override string Title => $"{_monday:d MMM} to {_monday.AddDays(6):d MMM}";
    public override bool FullWidth => true;

    public override Control Header()
    {
        var title = Ui.Plain(new TextBlock { Text = Title, FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Ui.Ink, HorizontalAlignment = HorizontalAlignment.Center }, () => Go(MondayOf(Today)), $"{Title}. Go to this week");
        title.MinWidth = 210;
        ToolTip.SetTip(title, "Go to this week");
        var week = Ui.Row(0, Ui.Icon(Ui.Left, "Previous week", () => Go(_monday.AddDays(-7))), title, Ui.Icon(Ui.Right, "Next week", () => Go(_monday.AddDays(7))));
        week.HorizontalAlignment = HorizontalAlignment.Center;
        if (Shell.Wide) return week;
        var filter = Ui.Even(8, Ui.Choice("Everything", !_cookingOnly, () => { _cookingOnly = false; Redraw(); }), Ui.Choice("Cooking only", _cookingOnly, () => { _cookingOnly = true; Redraw(); }));
        filter.Margin = new(12, 0, 12, 6);
        return Ui.Column(6, week, filter);
    }

    void Go(DateOnly monday)
    {
        _monday = monday;
        Offset = default;
        Shown = false;
        Redraw();
    }

    public override Control Body() => Shell.Wide ? Grid() : List();

    // Phone

    StackPanel List()
    {
        var problems = PlanCheck.Problems(Plan);
        var list = Ui.Column(20);
        StartAt = null;
        foreach (var day in Days)
        {
            var cookings = Plan.Cookings.Where(c => c.Date == day).ToList();
            var shop = Plan.ShoppingDays.FirstOrDefault(d => d.Date == day);
            if (_cookingOnly && cookings.Count == 0 && shop is null) continue;

            var add = Ui.Icon(Ui.Plus, $"Add to {Ui.Day(day)}", () => { });
            add.Click += (_, _) => Ui.Menu(add, AddItems(day));
            var name = Ui.Row(6, Ui.Text($"{day:ddd d}", 17, weight: FontWeight.Bold), day == Today ? Ui.Text("Today", 17, Ui.Muted) : null);
            var section = Ui.Column(8, Ui.Fill(name, add));
            if (shop is not null) section.Children.Add(Ui.Plain(Ui.Text("Go shopping", 15, Ui.Blue, FontWeight.SemiBold), () => Open(new ShoppingPage(shop.Id)), null, Ui.Tint));
            foreach (var c in cookings) section.Children.Add(CookingCard(c, problems));
            if (!_cookingOnly)
            {
                var meals = Plan.Meals.Where(m => m.Date == day).OrderBy(m => m.Slot).ToList();
                if (meals.Count > 0) section.Children.Add(Ui.Rows(meals.Select(m => MealRow(m, problems))));
                else section.Children.Add(Ui.Small("No meals planned"));
            }
            if (day == Today) StartAt = section;
            list.Children.Add(section);
        }
        if (list.Children.Count == 0) list.Children.Add(Ui.Text("No cooking planned this week.", color: Ui.Muted));
        return list;
    }

    IEnumerable<(string, Action)> AddItems(DateOnly day)
    {
        foreach (var slot in Slots)
            if (!Plan.Meals.Any(m => m.Date == day && m.Slot == slot)) yield return (slot.ToString(), () => Open(new MealPage(day, slot)));
        yield return ("Cooking", () => Open(new CookingPage(day)));
        if (Plan.ShoppingDays.All(d => d.Date != day)) yield return ("Shopping", () => Save(_ => new() { ShoppingDays = [new(Guid.CreateVersion7(), day)] }));
    }

    Control CookingCard(Cooking c, IReadOnlyList<Problem> problems)
    {
        var card = Ui.Column(4, Ui.Fill(Ui.Text("Cook", 16, Ui.OnAccent, FontWeight.Bold), Ui.Text(Ui.Minutes(CookingPage.TotalMinutes(Plan, c)), 16, Ui.OnAccent, FontWeight.Bold)));
        foreach (var i in c.Items) card.Children.Add(Ui.Fill(Ui.Text(i.Name, color: Ui.OnAccent), Ui.Text(Ui.Portions(i.Portions), color: Ui.OnAccent)));
        foreach (var p in problems.Where(p => p.Kind == ProblemKind.Unassigned && c.Items.Any(i => i.Id == p.CookItemId))) card.Children.Add(Ui.Warning(p.Text));
        return Ui.Plain(card, () => Open(new CookingPage(c)), $"Cook on {Ui.Day(c.Date)}", Ui.Accent);
    }

    Control MealRow(Meal m, IReadOnlyList<Problem> problems)
    {
        var text = Ui.Column(0, Ui.Text(Describe(m)));
        if (From(m) is { } from) text.Children.Add(Ui.Small(from));
        foreach (var p in problems.Where(p => p.MealId == m.Id)) text.Children.Add(Ui.Text(p.Text, 13, Ui.WarnInk, FontWeight.SemiBold));
        var slot = Ui.Text(m.Slot.ToString(), color: Ui.Muted);
        slot.Width = 76;
        slot.VerticalAlignment = VerticalAlignment.Top;
        var row = new DockPanel { HorizontalSpacing = 10 };
        DockPanel.SetDock(slot, Dock.Left);
        row.Children.AddRange([slot, text]);
        var b = Ui.Plain(row, () => Open(new MealPage(m.Date, m.Slot)), $"{m.Slot} on {Ui.Day(m.Date)}: {Describe(m)}");
        b.CornerRadius = default;
        return b;
    }

    static string Describe(Meal m) => string.Join(", ", m.Parts.Select(p => p.Kind == PartKind.Item && p.Amount is not null ? $"{Amounts.Format(p.Amount, p.Unit)} {p.Name}" : p.Portions > 1 ? $"{p.Name} × {p.Portions}" : p.Name));

    string? From(Meal m)
    {
        var days = m.Parts.Where(p => p.Kind == PartKind.Cooked)
            .Select(p => Plan.Cookings.FirstOrDefault(c => c.Items.Any(i => i.Id == p.CookItemId)))
            .Where(c => c is not null).Select(c => c!.Date).Distinct().Order().ToList();
        if (days.Count == 0) return m.Parts.Any(p => p.Kind == PartKind.Quick) ? "quick recipe" : null;
        return "cooked " + string.Join(" and ", days.Select(d => d == m.Date ? "today" : d.ToString("ddd")));
    }

    // Computer

    StackPanel Grid()
    {
        var problems = PlanCheck.Problems(Plan);
        var (cooking, item) = Plan.Cookings.SelectMany(c => c.Items.Select(i => (c, i))).FirstOrDefault(x => x.i.Id == _selected);
        var info = item is null ? Ui.Text("Click something you cook to see the meals it covers.", color: Ui.Muted)
            : Ui.Text($"{item.Name}, cooked {cooking!.Date:ddd}: {Ui.Portions(item.Portions)}. {CookingPage.Uses(Plan, item)}");
        Control top = item is null ? info : Ui.Fill(info, Ui.Secondary("Open cooking", () => Open(new CookingPage(cooking!))));
        top.MinHeight = 48;

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8, };
        grid.ColumnDefinitions.Add(new(80, GridUnitType.Pixel));
        for (var i = 0; i < 7; i++) grid.ColumnDefinitions.Add(new(1, GridUnitType.Star));
        for (var i = 0; i < 2 + Slots.Length; i++) grid.RowDefinitions.Add(new(GridLength.Auto));
        void Put(Control c, int row, int column)
        {
            Avalonia.Controls.Grid.SetRow(c, row);
            Avalonia.Controls.Grid.SetColumn(c, column);
            grid.Children.Add(c);
        }
        void Label(string text, int row)
        {
            var t = Ui.Text(text, 14, Ui.Muted, FontWeight.SemiBold);
            t.VerticalAlignment = VerticalAlignment.Top;
            t.Margin = new(0, 10, 0, 0);
            Put(t, row, 0);
        }

        Label("Cook", 1);
        for (var s = 0; s < Slots.Length; s++) Label(Slots[s].ToString(), 2 + s);
        var column = 1;
        foreach (var day in Days)
        {
            Put(Ui.Row(6, Ui.Text($"{day:ddd d}", 15, weight: FontWeight.Bold), day == Today ? Ui.Text("Today", 15, Ui.Muted) : null), 0, column);
            Put(CookCell(day, problems), 1, column);
            for (var s = 0; s < Slots.Length; s++) Put(MealCell(day, Slots[s], problems), 2 + s, column);
            column++;
        }
        return Ui.Column(12, top, grid);
    }

    StackPanel CookCell(DateOnly day, IReadOnlyList<Problem> problems)
    {
        var cell = Ui.Column(4);
        if (Plan.ShoppingDays.FirstOrDefault(d => d.Date == day) is { } shop) cell.Children.Add(Compact(Ui.Plain(Ui.Text("Go shopping", 14, Ui.Blue, FontWeight.SemiBold), () => Open(new ShoppingPage(shop.Id)), null, Ui.Tint)));
        foreach (var i in Plan.Cookings.Where(c => c.Date == day).SelectMany(c => c.Items))
        {
            var on = i.Id == _selected;
            var warn = problems.Any(p => p.Kind == ProblemKind.Unassigned && p.CookItemId == i.Id);
            var color = on ? Ui.OnAccent : warn ? Ui.WarnInk : Ui.Blue;
            var b = Compact(Ui.Plain(Ui.Fill(Ui.Text(i.Name, 14, color), Ui.Text(i.Portions.ToString(), 14, color, FontWeight.Bold)), () => { _selected = on ? null : i.Id; Redraw(); }, $"{i.Name}, {Ui.Portions(i.Portions)}", on ? Ui.Accent : warn ? Ui.Warn : Ui.Surface));
            b.BorderBrush = warn && !on ? Ui.WarnInk : Ui.Blue;
            b.BorderThickness = new(2);
            cell.Children.Add(b);
        }
        var add = Compact(Ui.Plain(Ui.Small("Add"), () => { }, $"Add cooking or shopping on {Ui.Day(day)}"));
        add.Click += (_, _) => Ui.Menu(add, [
            .. Plan.Cookings.Where(c => c.Date == day).Select(c => ("Change this cooking", (Action)(() => Open(new CookingPage(c))))),
            .. AddItems(day).Where(x => x.Item1 is "Cooking" or "Shopping")]);
        cell.Children.Add(add);
        return cell;
    }

    static Button Compact(Button b)
    {
        b.MinHeight = 36;
        b.Padding = new(8, 6);
        b.CornerRadius = new(8);
        return b;
    }

    Control MealCell(DateOnly day, MealSlot slot, IReadOnlyList<Problem> problems)
    {
        var meal = Plan.Meals.FirstOrDefault(m => m.Date == day && m.Slot == slot);
        var on = meal is not null && _selected is not null && meal.Parts.Any(p => p.CookItemId == _selected);
        var text = Ui.Column(2, meal is null ? Ui.Small("Add") : Ui.Text(Describe(meal), 14, weight: on ? FontWeight.SemiBold : FontWeight.Normal));
        text.VerticalAlignment = VerticalAlignment.Top;
        foreach (var p in problems.Where(p => meal is not null && p.MealId == meal.Id)) text.Children.Add(Ui.Text(p.Text, 13, Ui.WarnInk, FontWeight.SemiBold));
        var b = Compact(Ui.Plain(text, () => Open(new MealPage(day, slot)), $"{slot} on {Ui.Day(day)}: {(meal is null ? "add" : Describe(meal))}", on ? Ui.Tint : meal is null ? Brushes.Transparent : Ui.Surface));
        b.MinHeight = 64;
        b.VerticalAlignment = VerticalAlignment.Stretch;
        b.VerticalContentAlignment = VerticalAlignment.Top;
        b.BorderThickness = new(2);
        b.BorderBrush = on ? Ui.Blue : meal is null ? Ui.Line : Ui.Surface;
        return b;
    }
}
