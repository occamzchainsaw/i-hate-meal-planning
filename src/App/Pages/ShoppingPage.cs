using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MealPlanning.Core;

namespace MealPlanning.App.Pages;

/// <summary>The list for one shopping day. Everything on it works without a connection.</summary>
sealed class ShoppingPage(Guid? dayId) : Page
{
    readonly TextBox _new = Ui.Input("Add an item", example: "Add an item"), _amount = Ui.Input("Amount");
    Guid? _day = dayId;
    string? _editing;
    bool _hooked;

    public ShoppingPage() : this(null) { }

    List<ShoppingDay> Days => [.. Plan.ShoppingDays.OrderBy(d => d.Date)];
    ShoppingDay? Day => Days.FirstOrDefault(d => d.Id == _day) ?? Days.FirstOrDefault(d => d.Date >= Today) ?? Days.LastOrDefault();

    public override string Title => "Shopping";
    public override bool Typing => _editing is not null || _new.IsFocused && !string.IsNullOrEmpty(_new.Text);

    public override Control? Header()
    {
        if (Day is not { } day) return null;
        var days = Days;
        var at = days.IndexOf(day);
        Control Arrow(string path, string name, int to)
        {
            var b = Ui.Icon(path, name, () => { _day = days[to].Id; _editing = null; Offset = default; Shown = false; Redraw(); });
            b.IsVisible = to >= 0 && to < days.Count;
            return b;
        }
        var next = Shopping.NextShop(Plan, day);
        var title = Ui.Column(0, Ui.Text($"Shop on {Ui.Day(day.Date)}", 20, weight: FontWeight.Bold), Ui.Text(next is null ? "Covers everything planned after it" : $"Covers everything until {Ui.Day(next.Value)}", 14, Ui.Muted));
        foreach (var t in title.Children.OfType<TextBlock>()) t.TextAlignment = TextAlignment.Center;
        var row = new Grid { ColumnDefinitions = new("44,*,44"), MinHeight = 48 };
        var (left, right) = (Arrow(Ui.Left, "Earlier list", at - 1), Arrow(Ui.Right, "Later list", at + 1));
        Grid.SetColumn(title, 1);
        Grid.SetColumn(right, 2);
        row.Children.AddRange([left, title, right]);
        return row;
    }

    public override Control Body()
    {
        if (Day is not { } day) return Ui.Text("No shopping day yet. Add one to a day on the plan.", color: Ui.Muted);
        var lines = Shopping.List(Plan, day);
        var page = Ui.Column(12);
        var open = lines.Where(l => !l.Checked).ToList();
        if (open.Count > 0) page.Children.Add(Ui.Rows(open.Select(l => Row(day, l))));
        else page.Children.Add(Ui.Text(lines.Count == 0 ? "Nothing to buy." : "You have everything.", color: Ui.Muted));
        if (lines.Any(l => l.Checked))
        {
            page.Children.Add(Ui.Heading("In the basket"));
            page.Children.Add(Ui.Rows(lines.Where(l => l.Checked).Select(l => Row(day, l))));
        }
        page.Children.Add(Ui.Secondary("Things you never buy", () => Open(new DontBuyPage())));
        page.Children.Add(Ui.Confirm("Remove this shopping day", "Really remove? Its ticks and your own items go too.", () => Save(_ => new() { DeleteShoppingDays = [day.Id] }, () => { _day = null; Redraw(); })));
        return page;
    }

    Control Row(ShoppingDay day, ShoppingLine line)
    {
        if (_editing == line.Key) return EditRow(day, line);
        var color = line.Checked ? Ui.Muted : Ui.Ink;
        var box = new Border
        {
            Width = 22, Height = 22, CornerRadius = new(5), BorderThickness = new(2), BorderBrush = line.Checked ? Ui.Accent : Ui.Muted, Background = line.Checked ? Ui.Accent : Brushes.Transparent,
            Child = line.Checked ? new Viewbox { Child = Ui.Shape("M6,12.5 L10.5,17 L18,8", Ui.OnAccent) } : null, VerticalAlignment = VerticalAlignment.Center,
        };
        var name = Ui.Text(line.Name, color: color, weight: line.Checked ? FontWeight.Normal : FontWeight.SemiBold);
        if (line.Checked) name.TextDecorations = TextDecorations.Strikethrough;
        var text = Ui.Column(0, name, line.Checked ? null : Ui.Small(line.Why));
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = new DockPanel { HorizontalSpacing = 12 };
        DockPanel.SetDock(box, Dock.Left);
        content.Children.AddRange([box, Ui.Fill(text, Ui.Text(Amounts.Format(line.Amount, line.Unit), color: color))]);
        var tick = Ui.Plain(content, () => Model.Mark(Shopping.Tick(Plan, day, line, !line.Checked, DateTimeOffset.UtcNow)), $"{line.Name} {Amounts.Format(line.Amount, line.Unit)}, {(line.Checked ? "in the basket" : "to buy")}");
        tick.CornerRadius = default;
        tick.MinHeight = 48;

        var more = Ui.Icon("M12,5 L12,5.1 M12,12 L12,12.1 M12,19 L12,19.1", $"Change or remove {line.Name}", () => { });
        more.Click += (_, _) => Ui.Menu(more, [
            .. line.Manual ? [] : new (string, Action)[] { ("Change amount", () => { _editing = line.Key; _amount.Text = line.Needed?.ToString("0.##") ?? ""; Redraw(); }) },
            .. line.Manual ? [] : new (string, Action)[] { ("Never buy this", () => Save(_ => new() { DontBuy = [line.Name] })) },
            ("Remove from list", () => Model.Mark(Shopping.Remove(Plan, day, line, DateTimeOffset.UtcNow)))]);
        var row = Ui.Fill(tick, more);
        row.HorizontalSpacing = 0;
        return row;
    }

    Control EditRow(ShoppingDay day, ShoppingLine line)
    {
        PlainItemPage.Detach(_amount);
        _amount.Width = 110;
        var row = Ui.Fill(Ui.Text(line.Unit == "" ? line.Name : $"{line.Name}, in {line.Unit}"), _amount, Ui.Link("Save", () =>
        {
            if (decimal.TryParse(_amount.Text?.Replace(',', '.'), out var amount) && amount > 0)
            {
                _editing = null;
                Model.Mark(Shopping.SetAmount(Plan, day, line, amount, DateTimeOffset.UtcNow));
            }
            else _amount.Focus();
        }, $"Save the amount of {line.Name}"));
        row.Margin = new(14, 4, 0, 4);
        return row;
    }

    public override Control? Bar()
    {
        if (Day is null) return null;
        PlainItemPage.Detach(_new);
        if (!_hooked)
        {
            _hooked = true;
            _new.KeyDown += (_, e) => { if (e.Key == Key.Enter) Add(); };
        }
        var add = Ui.Primary("Add", Add);
        add.Width = 80;
        return Ui.Fill(_new, add);
    }

    void Add()
    {
        if (Day is not { } day || string.IsNullOrWhiteSpace(_new.Text)) return;
        var name = _new.Text;
        _new.Text = "";
        Model.Mark(Shopping.AddManual(day, name, DateTimeOffset.UtcNow));
        _new.Focus();
    }
}

/// <summary>Ingredients that stay in the recipes but are left off every shopping list.</summary>
sealed class DontBuyPage : Page
{
    readonly TextBox _new = Ui.Input("Name of an ingredient", example: "Water");
    bool _hooked;

    public override string Title => "Things you never buy";
    public override bool Typing => !string.IsNullOrEmpty(_new.Text);

    public override Control Body()
    {
        var names = Plan.DontBuy.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return Ui.Column(12, Ui.Text("They stay in your recipes but never go on a shopping list. The name has to match the one in the recipe.", 14, Ui.Muted),
            names.Count == 0 ? Ui.Text("Nothing yet.", color: Ui.Muted) : Ui.Rows(names.Select(n =>
            {
                var row = Ui.Fill(Ui.Text(n, weight: FontWeight.SemiBold), Ui.Link("Buy again", () => Save(_ => new() { BuyAgain = [n] }), $"Buy {n} again"));
                row.Margin = new(14, 2, 4, 2);
                return row;
            })));
    }

    public override Control Bar()
    {
        PlainItemPage.Detach(_new);
        if (!_hooked)
        {
            _hooked = true;
            _new.KeyDown += (_, e) => { if (e.Key == Key.Enter) Add(); };
        }
        var add = Ui.Primary("Add", Add);
        add.Width = 80;
        return Ui.Fill(_new, add);
    }

    void Add()
    {
        if (string.IsNullOrWhiteSpace(_new.Text)) return;
        var name = _new.Text.Trim();
        Save(_ => new() { DontBuy = [name] }, () => { _new.Text = ""; Redraw(); });
    }
}
