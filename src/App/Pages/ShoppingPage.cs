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
        var open = lines.Where(l => !l.Checked && !l.AtHome).ToList();
        if (open.Count > 0) page.Children.Add(Ui.Rows(open.Select(l => Row(day, l))));
        else page.Children.Add(Ui.Text(lines.Count == 0 ? "Nothing to buy." : "You have everything.", color: Ui.Muted));
        if (lines.Any(l => l.Checked))
        {
            page.Children.Add(Ui.Heading("In the basket"));
            page.Children.Add(Ui.Rows(lines.Where(l => l.Checked).Select(l => Row(day, l))));
        }
        if (lines.Any(l => l.AtHome))
        {
            page.Children.Add(Ui.Heading("You should have"));
            page.Children.Add(Ui.Rows(lines.Where(l => l.AtHome).Select(HomeRow)));
        }
        page.Children.Add(Ui.Secondary("What you have at home", () => Open(new HomePage())));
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
        var text = Ui.Column(0, name, line.Checked ? null : Ui.Small(line.Exact == "" ? line.Why : $"Needs {line.Exact}{(line.Home == "" ? "" : $", you have {line.Home}")}. {line.Why}"));
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = new DockPanel { HorizontalSpacing = 12 };
        DockPanel.SetDock(box, Dock.Left);
        content.Children.AddRange([box, Ui.Fill(text, Ui.Text(line.Text, color: color))]);
        var tick = Ui.Plain(content, () => Model.Mark(Shopping.Tick(Plan, day, line, !line.Checked, Now)), $"{line.Name} {line.Text}, {(line.Checked ? "in the basket" : "to buy")}");
        tick.CornerRadius = default;
        tick.MinHeight = 48;

        var more = Ui.Icon("M12,5 L12,5.1 M12,12 L12,12.1 M12,19 L12,19.1", $"Change or remove {line.Name}", () => { });
        more.Click += (_, _) => Ui.Menu(more, [
            .. line.Manual ? [] : new (string, Action)[] { ("Change amount", () => { _editing = line.Key; _amount.Text = line.Total?.ToString("0.##") ?? ""; Redraw(); }) },
            .. line.Manual ? [] : new (string, Action)[] { ("Shop sizes", () => Open(new ShopSizePage(line.Name))), ("Never buy this", () => Save(_ => new() { DontBuy = [line.Name] })) },
            ("Remove from list", () => Model.Mark(Shopping.Remove(Plan, day, line, Now)))]);
        var row = Ui.Fill(tick, more);
        row.HorizontalSpacing = 0;
        return row;
    }

    /// <summary>Nothing to buy, but worth a look before leaving. Tapping it corrects the amount.</summary>
    Control HomeRow(ShoppingLine line)
    {
        var text = Ui.Column(0, Ui.Text(line.Name, weight: FontWeight.SemiBold), Ui.Small(line.Exact == "" ? line.Why : $"Needs {line.Exact}. {line.Why}"));
        var row = Ui.Plain(Ui.Fill(text, Ui.Text(line.Home)), () => Open(new HomePage(line.Name)), $"{line.Name}, {line.Home} at home. Correct it");
        row.CornerRadius = default;
        row.MinHeight = 48;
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
                Model.Mark(Shopping.SetAmount(Plan, day, line, amount, Now));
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
        Model.Mark(Shopping.AddManual(day, name, Now));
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

/// <summary>How one ingredient is sold, so the lists can show what to buy.</summary>
sealed class ShopSizePage(string name) : Page
{
    TextBox? _sizes, _weight;
    string? _error;

    public override string Title => name;
    public override string Subtitle => "How it is sold, for every recipe that uses it";
    public override bool Typing => true;

    public override Control Body()
    {
        var item = Plan.ShopItem(name);
        if (_sizes is null)
        {
            _sizes = Ui.Input("Sizes", string.Join('\n', item?.Sizes.Select(s => Size(s, item.Unit)) ?? []), multiline: true, example: "500 ml\n1 l");
            _sizes.MinHeight = 110;
            _weight = Ui.Input("Weight of one piece", Weight(item) is { } w ? Size(w.Amount, w.In) : "", example: "180 g");
        }
        PlainItemPage.Detach(_sizes, _weight!);
        var use = Ingredients.Used(Plan).FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return Ui.Column(12, _error is null ? null : Ui.Warning(_error),
            item is not null && use is { Unclear.Count: > 0 } ? Ui.Warning($"Your recipes also use {string.Join(" and ", use.Unclear.Select(Unit))}. Those amounts get a line of their own.") : null,
            Ui.Labelled("Sizes, one on each line", _sizes),
            Ui.Text("Write 1 for things sold by the piece. Leave it empty if you can buy any amount.", 14, Ui.Muted),
            Ui.Labelled("Weight of one piece, if it is sold by the piece but a recipe weighs it, or the other way round", _weight!),
            item is null ? null : Ui.Secondary("Forget the sizes", () => Save(_ => new() { DeleteShopItems = [name] }, Close)));
    }

    public override Control Bar() => Ui.Even(8, Ui.Secondary("Cancel", Close), Ui.Primary("Save", Store));

    static string Unit(string u) => u == "" ? "pieces" : u;
    static string Size(decimal amount, string unit) => unit is "g" or "ml" ? Amounts.Format(amount, unit) : $"{amount:0.##} {unit}".Trim();
    static Measure? Weight(ShopItem? item) => item?.Measures.FirstOrDefault(m => m.Unit == "" && Amounts.Base(m.In).Unit is "g" or "ml");

    /// <summary>Reads "500 ml" or "6". Null if it is something else.</summary>
    public static (decimal Amount, string Unit)? Read(string text, IEnumerable<string>? knownUnits = null)
    {
        // The same reading as for ingredients, which needs a name behind the amount.
        if (IngredientLine.Parse(text + " x", knownUnits) is not { Amount: { } amount, Name: "x" } read) return null;
        var (factor, unit) = Amounts.Base(read.Unit);
        return (amount * factor, unit);
    }

    void Store()
    {
        var old = Plan.ShopItem(name);
        var sizes = (_sizes!.Text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l != "").Select(l => Read(l)).ToList();
        (decimal Amount, string Unit)? weight = string.IsNullOrWhiteSpace(_weight!.Text) ? null : Read(_weight.Text);
        _error = sizes.Contains(null) ? "Write each size like 500 ml, 1 kg or 6."
            : sizes.Select(s => s!.Value.Unit).Distinct().Count() > 1 ? "Use the same kind of unit for every size."
            : sizes.Count > 6 ? "Six sizes at most."
            : !string.IsNullOrWhiteSpace(_weight.Text) && weight is not { Unit: "g" or "ml" } ? "Write the weight like 180 g."
            : null;
        if (_error is not null) { Redraw(); return; }

        var before = Weight(old);
        List<Measure> measures = [.. old?.Measures.Where(m => m != before) ?? []];
        if (weight is { } w) measures.Add(new() { Unit = "", Amount = w.Amount, In = w.Unit });
        // Without sizes the unit is still needed, for adding up.
        var unit = sizes.Count > 0 ? sizes[0]!.Value.Unit : old?.Unit ?? Ingredients.Used(Plan).FirstOrDefault(i => i.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Units.FirstOrDefault() ?? "";
        Save(_ => new() { ShopItems = [new() { Name = name, Unit = unit, Sizes = [.. sizes.Select(s => s!.Value.Amount)], Measures = measures, ByHand = true }] }, Close);
    }
}

/// <summary>What is at home, as far as the app can tell. Made for looking through it quickly and correcting what is wrong.</summary>
sealed class HomePage(string? edit) : Page
{
    readonly TextBox _new = Ui.Input("Add something you have", example: "200 g feta"), _amount = Ui.Input("Amount");
    string? _editing = edit, _filled, _error;
    bool _hooked;

    public HomePage() : this(null) { }

    public override string Title => "At home";
    public override string Subtitle => "Worked out from your ticks and your plan";
    public override bool Typing => _editing is not null || !string.IsNullOrEmpty(_new.Text);

    public override Control Body()
    {
        var stock = new Home(Plan).At(Now.DateTime);
        return Ui.Column(12, _error is null ? null : Ui.Warning(_error),
            stock.Count == 0 ? Ui.Text("Nothing yet.", color: Ui.Muted) : Ui.Rows(stock.Select(s => s.Name.Equals(_editing, StringComparison.OrdinalIgnoreCase) ? EditRow(s) : Row(s))));
    }

    Control Row(HomeStock s)
    {
        var text = Ui.Plain(Ui.Fill(Ui.Text(s.Name, weight: FontWeight.SemiBold), Ui.Text(s.Text)), () => { _editing = s.Name; _error = null; Redraw(); }, $"{s.Name}, {s.Text}. Change it");
        text.CornerRadius = default;
        text.MinHeight = 48;
        var row = Ui.Fill(text, Ui.Link("Gone", () => Count(s.Name, []), $"{s.Name} is gone"));
        row.HorizontalSpacing = 0;
        return row;
    }

    Control EditRow(HomeStock s)
    {
        PlainItemPage.Detach(_amount);
        _amount.Width = 130;
        if (_filled != _editing) (_filled, _amount.Text) = (_editing, s.Amounts.Any(a => a.Amount is null) ? "" : s.Text);
        var row = Ui.Fill(Ui.Text(s.Name), _amount, Ui.Link("Save", () =>
        {
            // Pieces and grams that cannot be added up are written as 2 + 300 g.
            var parts = (_amount.Text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var read = parts.Select(p => ShopSizePage.Read(p, s.Amounts.Select(a => a.Unit))).ToList();
            if (parts is ["0"]) Count(s.Name, []);
            else if (read.Contains(null)) { _error = "Write the amount like 300 g, 1 l or 2. Leave it empty if you have some."; Redraw(); }
            else Count(s.Name, read.Count == 0 ? [new()] : [.. read.Select(a => new HomeAmount(a!.Value.Amount, a.Value.Unit))]);
        }, $"Save the amount of {s.Name}"));
        row.Margin = new(14, 4, 0, 4);
        return row;
    }

    void Count(string name, IReadOnlyList<HomeAmount> amounts) =>
        Save(s => new() { Home = [Home.Count(s, name, amounts, Now)] }, () => { (_editing, _filled, _error) = (null, null, null); Redraw(); });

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
        if (IngredientLine.Parse(_new.Text ?? "", Ingredients.Used(Plan).SelectMany(i => i.Units)) is not { } i) return;
        Save(s => new() { Home = [Home.Count(s, i.Name, [new(i.Amount, i.Amount is null ? "" : i.Unit)], Now)] }, () => { _new.Text = ""; Redraw(); });
    }
}
