using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MealPlanning.App;
using MealPlanning.App.Pages;
using MealPlanning.Core;
using MealPlanning.Server;
using Microsoft.AspNetCore.Builder;

namespace MealPlanning.Tests;

/// <summary>Uses the real app, in a window that is not shown, against the real server. SCREENSHOTS=folder saves a picture of every screen.</summary>
public sealed class AppTests : IAsyncLifetime
{
    static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(Setup));

    public static class Setup
    {
        public static AppBuilder BuildAvaloniaApp() =>
            AppBuilder.Configure<App.App>().UseSkia().UseHeadless(new() { UseHeadlessDrawing = false }).WithInterFont();
    }

    sealed class NoUpdates : IPlatform
    {
        public string DataDir => "";
        public string? Newer;
        public Task<string?> CheckForUpdateAsync() => Task.FromResult(Newer);
        public Task InstallUpdateAsync(Action<int> progress) => Task.CompletedTask;
        public bool ScreenStaysOn;
        public void KeepScreenOn(bool on) => ScreenStaysOn = on;
    }

    /// <summary>Lets a test pull the plug.</summary>
    sealed class Network() : DelegatingHandler(new SocketsHttpHandler())
    {
        public bool Down;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) =>
            Down ? throw new HttpRequestException("down") : base.SendAsync(r, c);
    }

    readonly string _dir = Directory.CreateTempSubdirectory("meal-planning-").FullName;
    readonly Network _network = new();
    readonly NoUpdates _platform = new();
    Store _store = null!;
    WebApplication _server = null!;
    string _address = "";
    AppModel _model = null!;
    Shell _shell = null!;
    Window _window = null!;

    /// <summary>In every test it is the morning of the Monday of this week.</summary>
    static readonly DateOnly Monday = new(2030, 1, 7);
    static string Day(DateOnly d) => d.ToString("ddd d MMM", System.Globalization.CultureInfo.InvariantCulture);

    public async Task InitializeAsync()
    {
        int Port()
        {
            using var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            return ((IPEndPoint)l.LocalEndpoint).Port;
        }
        _store = new Store(Path.Combine(_dir, "server"));
        var port = Port();
        _address = $"http://127.0.0.1:{port}";
        _server = PlanServer.Build([], _store, port, Port());
        await _server.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    // Using the app

    static Task Run(Func<Task> test) => Session.Dispatch(async () => { await test(); return 0; }, CancellationToken.None);

    async Task Start(double width = 412, bool connect = true)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        MealPlanning.App.Page.Clock = () => Monday.ToDateTime(new(9, 0)) + time.Elapsed;
        _model = new AppModel(Path.Combine(_dir, "app"), _network);
        if (connect && _model.Connection is null) Assert.Null(await _model.ConnectAsync(_address, _store.NewPairingCode(DateTimeOffset.UtcNow)));
        _shell = new Shell(_model, _platform);
        _window = new Window { Width = width, Height = width > 900 ? 860 : 900, Content = _shell };
        _window.Show();
        await Settle();
    }

    static async Task Settle()
    {
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(5); }
    }

    static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++) await Settle();
        Assert.True(done());
        await Settle();
    }

    IEnumerable<T> All<T>() where T : Control => _window.GetVisualDescendants().OfType<T>().Where(c => c.IsEffectivelyVisible);
    static string NameOf(Button b) => AutomationProperties.GetName(b) ?? string.Join(" ", b.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
    Button Find(string name) => All<Button>().FirstOrDefault(b => NameOf(b) == name) ?? throw new Xunit.Sdk.XunitException($"No button '{name}'. There are: {string.Join(" | ", All<Button>().Select(NameOf))}");
    bool Sees(string text) => All<TextBlock>().Any(t => t.Text?.Contains(text) ?? false);

    async Task Click(string name)
    {
        var b = Find(name);
        Assert.True(b.IsEffectivelyEnabled, $"'{name}' is disabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Settle();
    }

    async Task ClickAndSave(string name)
    {
        var before = _model.Plan.Revision;
        await Click(name);
        await Until(() => _model.Plan.Revision != before || _model.Message is not null);
        Assert.Null(_model.Message);
    }

    async Task Pick(string button, string item)
    {
        await Click(button);
        var menu = Ui.LastMenu!.Items.OfType<MenuItem>().FirstOrDefault(m => (string?)m.Header == item);
        Assert.True(menu is not null, $"No menu item '{item}'");
        Ui.LastMenu.Hide();
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Settle();
    }

    async Task Type(string box, string text)
    {
        var t = All<TextBox>().First(x => AutomationProperties.GetName(x) == box);
        t.Text = text;
        await Settle();
    }

    async Task Picture(string name)
    {
        await Settle();
        if (Environment.GetEnvironmentVariable("SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        _window.CaptureRenderedFrame()!.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    // A realistic week

    static readonly Recipe Curry = new()
    {
        Id = Guid.NewGuid(), Name = "Chicken curry with spinach", Portions = 3, Minutes = 45, KcalPerPortion = 520,
        Ingredients = [new("Chicken breast", 450, "g"), new("Onion", 1), new("Coconut milk", 400, "ml"), new("Spinach", 200, "g"), new("Curry paste", 2, "tbsp"), new("Salt")],
        Steps = ["Cut the onion and fry it for 5 minutes.", "Add the chicken and the curry paste. Fry until the chicken is no longer pink.", "Add the coconut milk and cook for 20 minutes. Stir in the spinach at the end."],
    };
    static readonly Recipe Soup = new() { Id = Guid.NewGuid(), Name = "Tomato soup", Portions = 4, Minutes = 35, Ingredients = [new("Tomato", 1000, "g"), new("Onion", 2), new("Vegetable stock", 750, "ml")] };
    static readonly Recipe Wraps = new() { Id = Guid.NewGuid(), Name = "Hummus wraps", Portions = 1, Minutes = 10, Ingredients = [new("Tortilla", 2), new("Hummus", 60, "g")] };

    void Fill()
    {
        MealPart Eat(CookItem i) => new() { Kind = PartKind.Cooked, Name = i.Name, CookItemId = i.Id, RecipeId = i.RecipeId };
        MealPart Bread() => new() { Kind = PartKind.Item, Name = "Bread", Amount = 80, Unit = "g" };
        Meal On(int day, MealSlot slot, params MealPart[] parts) => new() { Id = Guid.NewGuid(), Date = Monday.AddDays(day), Slot = slot, Parts = parts };
        CookItem curry = new() { Id = Guid.NewGuid(), RecipeId = Curry.Id, Name = Curry.Name, Portions = 3 }, rice = new() { Id = Guid.NewGuid(), Name = "Rice", Portions = 3, AmountPerPortion = 60, Unit = "g" },
            soup = new() { Id = Guid.NewGuid(), RecipeId = Soup.Id, Name = Soup.Name, Portions = 4 };
        _store.Apply(new ChangeSet
        {
            Recipes = [Curry, Soup, Wraps],
            Cookings = [new() { Id = Guid.NewGuid(), Date = Monday.AddDays(1), Items = [curry, rice] }, new() { Id = Guid.NewGuid(), Date = Monday.AddDays(4), ReadyBy = MealSlot.Lunch, Items = [soup] }],
            ShoppingDays = [new(Guid.NewGuid(), Monday), new(Guid.NewGuid(), Monday.AddDays(4))],
            Meals =
            [
                On(0, MealSlot.Lunch, new MealPart { Kind = PartKind.Quick, Name = Wraps.Name, RecipeId = Wraps.Id }), On(0, MealSlot.Dinner, new MealPart { Kind = PartKind.Text, Name = "Eating out" }),
                On(1, MealSlot.Dinner, Eat(curry), Eat(rice)), On(2, MealSlot.Dinner, Eat(curry), Eat(rice)), On(3, MealSlot.Lunch, Eat(curry), Eat(rice)),
                On(4, MealSlot.Lunch, Eat(soup), Bread()), On(5, MealSlot.Lunch, Eat(soup), Bread()), On(6, MealSlot.Lunch, Eat(soup)),
            ],
        });
    }

    [Fact]
    public Task Connects_with_a_code() => Run(async () =>
    {
        await Start(connect: false);
        await Picture("connect");
        await Type("Address of the server", _address);
        await Type("Code", "nope");
        await Click("Connect");
        await Until(() => Sees("wrong or has expired"));
        var code = _store.NewPairingCode(DateTimeOffset.UtcNow);
        await Type("Code", $" {code[..4].ToLowerInvariant()}-{code[4..]}");
        await Click("Connect");
        await Until(() => _model.Connection is not null && Sees("No meals planned"));
    });

    [Fact]
    public Task Every_screen_opens() => Run(async () =>
    {
        Fill();
        await Start();
        await Click("Next week");
        Assert.True(Sees("14 Jan to 20 Jan"));
        await Click("14 Jan to 20 Jan. Go to this week");
        Assert.True(Sees("7 Jan to 13 Jan"));
        await Picture("week");
        Assert.True(Sees("1 portion without a meal"));
        await Click($"Cook on {Day(Monday.AddDays(1))}");
        await Picture("cooking");
        await Click($"Open the recipe for {Curry.Name}");
        await Picture("recipe-from-plan");
        Assert.True(Sees("450 g"));
        await Click("Single portion");
        Assert.True(Sees("150 g") && Sees("⅓"));
        await Click("Back");
        await Click("Move to another day");
        await Click("Thu 10");
        await Picture("move");
        await Click("Cancel");
        await Click($"Choose meals for {Curry.Name}");
        await Picture("choose-meals");
        await Click("Back");
        await Click("Add something without a recipe");
        await Picture("add-plain");
        await Click("Back");
        await Click("Back");
        await Click($"Lunch on {Day(Monday.AddDays(4))}: Tomato soup, 80 g Bread");
        await Picture("meal");
        await Click("Back");
        await Click("Recipes");
        await Picture("recipes");
        await Click("Tomato soup");
        Assert.True(Sees("250 g"));
        await Click("4");
        Assert.True(Sees("1 kg"));
        await Picture("recipe");
        await Click("Change recipe");
        await Picture("edit-recipe");
        await Click("Back");
        await Click("Back");
        await Click("Shopping");
        await Picture("shopping");
        await Click("Settings");
        await Picture("settings");
    });

    [Fact]
    public Task Wide_window_shows_a_grid_and_highlights_the_meals_of_what_is_clicked() => Run(async () =>
    {
        Fill();
        await Start(1360);
        await Picture("wide");
        await Click($"{Curry.Name}, 3 portions");
        Assert.True(Sees("For Tue dinner, Wed dinner, Thu lunch."));
        await Picture("wide-selected");
        await Click("Open cooking");
        await Picture("wide-cooking");
        await Click("Shopping");
        await Picture("wide-shopping");
    });

    [Fact]
    public Task Plans_a_week_by_hand() => Run(async () =>
    {
        _store.Apply(new ChangeSet { Recipes = [Curry, Wraps] });
        await Start();
        var day = Day(Monday.AddDays(1));
        await Pick($"Add to {day}", "Cooking");
        await Click("Add a recipe");
        await ClickAndSave(Curry.Name);
        Assert.True(Sees("3 portions without a meal"));
        await ClickAndSave($"Fewer portions of {Curry.Name}");
        await Click($"Choose meals for {Curry.Name}");
        await ClickAndSave("Dinner");
        await Click("Back");
        Assert.True(Sees("1 portion without a meal"));
        await ClickAndSave("Lunch");
        await Click("Back");

        await Pick($"Add to {Day(Monday.AddDays(2))}", "Dinner");
        await ClickAndSave($"Add {Curry.Name}");
        await Click("Item with an amount");
        await Type("Name", "Bread");
        await Type("Amount", "80 g");
        await ClickAndSave("Add");
        await Click("Quick recipe");
        await ClickAndSave(Wraps.Name);
        await ClickAndSave($"More portions of {Wraps.Name}");
        await ClickAndSave("Remove Bread");
        await Click("Back");
        await Pick($"Add to {Day(Monday)}", "Shopping");
        await Until(() => _store.State.ShoppingDays.Count == 1);

        var s = _store.State;
        Assert.Equal(2, s.Cookings.Single().Items.Single().Portions);
        Assert.Equal(MealSlot.Lunch, s.Cookings.Single().ReadyBy);
        Assert.Equal([Curry.Name], s.Meals.Single(m => m.Date == Monday.AddDays(1)).Parts.Select(p => p.Name));
        Assert.Equal([(Curry.Name, 1), (Wraps.Name, 2)], s.Meals.Single(m => m.Date == Monday.AddDays(2)).Parts.Select(p => (p.Name, p.Portions)));
        Assert.Empty(PlanCheck.Problems(s));
    });

    [Fact]
    public Task Shopping_works_offline_and_is_sent_later() => Run(async () =>
    {
        Fill();
        await Start();
        await Click("Shopping");
        _network.Down = true;
        await Click("Chicken breast 450 g, to buy");
        await Until(() => !_model.Online);
        await Type("Add an item", "Kitchen roll");
        await Click("Add");
        Assert.True(Sees("Kitchen roll") && Sees("will be sent later"));
        await Picture("shopping-offline");
        Assert.Empty(_store.State.Marks);

        // The edits survive closing the app, and plan changes are refused.
        _window.Close();
        await Start();
        await Click("Shopping");
        Find("Chicken breast 450 g, in the basket");
        Assert.False(await _model.ChangeAsync(s => new() { DeleteMeals = [s.Meals[0].Id] }));

        _network.Down = false;
        await _model.RefreshAsync();
        await Until(() => _model.Waiting == 0);
        Assert.Equal(2, _store.State.Marks.Count);
    });

    [Fact]
    public Task Scrolling_stops_as_soon_as_in_other_Android_apps() => Run(async () =>
    {
        // From Android's formula, for flicks of 200, 1000 and 4000 dp a second.
        foreach (var (v, distance, seconds) in new[] { (200, 11.8, 0.17), (1000, 193.6, 0.56), (-4000, -2150, 1.54) })
        {
            var f = Fling.Of(v);
            Assert.True(Math.Abs(f.Distance / distance - 1) < 0.03 && Math.Abs(f.Seconds / seconds - 1) < 0.03, $"{v}: {f}");
        }
        Assert.True(Fling.Progress(0) == 0 && Fling.Progress(1) == 1 && Fling.Progress(0.3) > 0.6);

        Fill();
        await Start();
        var view = All<ScrollViewer>().First(v => v.Tag is WeekPage);
        double speed = 0, from = 0;
        view.AddHandler(Avalonia.Input.InputElement.ScrollGestureInertiaStartingEvent, (_, e) => (speed, from) = (e.Inertia.Y, view.Offset.Y), handledEventsToo: true);

        async Task Flick(double step)
        {
            // Tried again if the computer is too busy to move the finger evenly.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                (speed, view.Offset) = (0, default);
                var y = 700.0;
                var finger = _window.TouchBegin(new(200, y));
                for (var i = 0; i < 8; i++)
                {
                    await Task.Delay(10);
                    _window.TouchMove(finger, new(200, y -= step));
                }
                _window.TouchEnd(finger, new(200, y));
                if (speed != 0) return;
            }
            Assert.Fail("The flick was never recognised.");
        }
        async Task<double> Rest()
        {
            var time = System.Diagnostics.Stopwatch.StartNew();
            var (last, moved) = (view.Offset.Y, 0.0);
            while (time.Elapsed.TotalSeconds - moved < 0.4)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                await Task.Delay(5);
                if (view.Offset.Y != last) (last, moved) = (view.Offset.Y, time.Elapsed.TotalSeconds);
            }
            return moved;
        }

        await Flick(5);
        var took = await Rest();
        var (far, long_) = Fling.Of(speed);
        Assert.True(far > 1 && Math.Abs(view.Offset.Y - from - far) < 1, $"{speed}: went {view.Offset.Y - from}, not {far}");
        Assert.True(took < long_ + 0.3, $"{speed}: took {took}, not {long_}");

        // Touching the page stops it.
        await Flick(9);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        await Task.Delay(30);
        var hold = _window.TouchBegin(new(5, 500));
        var at = view.Offset.Y;
        await Rest();
        Assert.Equal(at, view.Offset.Y);
        Assert.True(at < from + Fling.Of(speed).Distance - 5);
        _window.TouchEnd(hold, new(5, 500));

        // It does not go past the end.
        view.Offset = new(0, 1e6);
        await Settle();
        var end = view.Offset.Y;
        await Flick(60);
        await Rest();
        Assert.Equal(end, view.Offset.Y);
    });

    [Fact]
    public Task Dark_colours_apply_at_once_and_are_remembered() => Run(async () =>
    {
        static Avalonia.Media.Color Of(Avalonia.Media.IBrush? b) => ((Avalonia.Media.ISolidColorBrush)b!).Color;
        static double Light(Avalonia.Media.Color c)
        {
            static double Part(byte v) => v / 255.0 <= 0.04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        static double Contrast(Avalonia.Media.IBrush a, Avalonia.Media.IBrush b)
        {
            var (x, y) = (Light(Of(a)), Light(Of(b)));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }
        void Readable()
        {
            foreach (var back in new[] { Ui.Ground, Ui.Surface, Ui.Tint })
                foreach (var text in new[] { Ui.Ink, Ui.Muted, Ui.Blue }) Assert.True(Contrast(text, back) >= 4.5, $"{text} on {back}");
            Assert.True(Contrast(Ui.OnAccent, Ui.Accent) >= 4.5 && Contrast(Ui.WarnInk, Ui.Warn) >= 4.5);
        }
        Fill();
        await Start();
        Assert.True(Light(Of(_shell.Background)) > 0.8);
        Readable();
        await Click("Settings");
        await Click("Dark");
        Assert.True(Light(Of(_shell.Background)) < 0.05 && Light(Of(_window.Background)) < 0.05);
        Readable();
        await Picture("dark-settings");
        _window.Close();
        await Start();
        Assert.True(Light(Of(_shell.Background)) < 0.05);
        await Picture("dark-week");
        // Every text stands out from the button it is on.
        foreach (var b in All<Button>().Where(b => b.Background is Avalonia.Media.ISolidColorBrush { Color.A: 255 }))
            foreach (var t in b.GetVisualDescendants().OfType<TextBlock>()) Assert.True(Contrast(t.Foreground!, b.Background!) >= 4.5, $"{t.Text}: {t.Foreground} on {b.Background}");
        await Click($"Cook on {Day(Monday.AddDays(1))}");
        await Picture("dark-cooking");
        await Click("Back");
        await Click("Recipes");
        await Click(Curry.Name);
        await Picture("dark-recipe");
        await Click("Change recipe");
        All<TextBox>().First().Focus();
        await Picture("dark-edit-recipe");
        await Click("Back");
        await Click("Back");
        await Click("Shopping");
        await Click("Onion 1, to buy");
        await Picture("dark-shopping");
        Ui.Menu(Find("Change or remove Onion"), [("Never buy this", () => { }), ("Remove from list", () => { })]);
        await Picture("dark-menu");
        Ui.LastMenu!.Hide();
        _window.Close();
        await Start(1280);
        await Picture("wide-dark");
        await Click("Settings");
        await Click("Light");
        Assert.True(Light(Of(_shell.Background)) > 0.8);
        await Click("System");
        Assert.Equal(Colours.System, new AppModel(Path.Combine(_dir, "app")).Colours);
    });

    [Fact]
    public Task Shows_what_is_at_home_and_takes_corrections() => Run(async () =>
    {
        Fill();
        var at = new DateTimeOffset(Monday.ToDateTime(new(8, 0)));
        _store.Apply(new ChangeSet { Home = [new() { Name = "Rice", Amounts = [new(900, "g")], At = at, Since = Monday }, new() { Name = "Spinach", Amounts = [new(80, "g")], At = at, Since = Monday }, new() { Name = "Salt", Amounts = [new()], At = at, Since = Monday }] });
        await Start();
        await Click("Shopping");
        Assert.True(Sees("You should have") && Sees("Needs 200 g, you have 80 g") && Sees("120 g"));
        await Picture("you-should-have");
        await Click("Coconut milk 400 ml, to buy");
        await Until(() => _store.State.Marks.Count == 1);

        // From the list straight to the amount.
        await Click("Rice, 900 g at home. Correct it");
        await Picture("at-home-edit");
        await Type("Amount", "a lot");
        await Click("Save the amount of Rice");
        Assert.True(Sees("Write the amount like"));
        await Type("Amount", "0,1 kg");
        await ClickAndSave("Save the amount of Rice");
        Assert.Equal(new HomeAmount(100, "g"), _store.State.HomeItem("Rice")!.Amounts.Single());
        Find("Coconut milk, 400 ml. Change it");

        await Type("Add something you have", "200 g feta");
        await ClickAndSave("Add");
        await Type("Add something you have", "Olive oil");
        await ClickAndSave("Add");
        Find("Olive oil, Have it. Change it");
        await Picture("at-home");
        await ClickAndSave("Spinach is gone");
        Assert.DoesNotContain("Spinach", All<Button>().Select(NameOf).Where(n => n.StartsWith("Spinach")));
        await Click("Salt, Have it. Change it");
        await ClickAndSave("Save the amount of Salt");
        Find("Salt, Have it. Change it");
        await Click("Back");
        Assert.True(Sees("Needs 180 g, you have 100 g") && !Sees("you have 80 g"));

        // It has a tab of its own, also without any shopping day.
        _store.Apply(new ChangeSet { DeleteShoppingDays = [.. _store.State.ShoppingDays.Select(d => d.Id)] });
        await Click("At home");
        Find("At home, selected");
        Find("Rice, 100 g. Change it");
        await Picture("at-home-tab");
        _window.Width = 360;
        await Picture("at-home-narrow");
        _window.Width = 1280;
        await Picture("at-home-wide");
    });

    [Theory]
    [InlineData("See https://example.com/soup?x=1, it is good.", "https://example.com/soup?x=1")]
    [InlineData("(from http://example.com/a_(b))", "http://example.com/a_(b)")]
    [InlineData("[Soup](https://example.com/soup) and www.example.org.", "https://example.com/soup", "https://www.example.org/")]
    [InlineData("example.com/soup\nhttps://example.com/x", "https://example.com/soup", "https://example.com/x")]
    [InlineData("1/2 cup, 1.5/2 or so. Write to me@example.com/x. e.g. nothing, file://x.y/z, https://")]
    public void Finds_links_in_text(string text, params string[] links) => Assert.Equal(links, Links.Find(text).Select(l => l.Address.AbsoluteUri));

    [Fact]
    public Task Opens_links_in_recipe_notes() => Run(async () =>
    {
        Fill();
        const string notes = "From https://example.com/curry-with-a-rather-long-name/and-something-behind-it and\nwww.example.org. Less salt next time.";
        _store.Apply(new ChangeSet { Recipes = [Curry with { Notes = notes, Steps = [] }] });
        await Start();
        var opened = new List<string>();
        var works = true;
        Shell.Browser = (_, address) => { opened.Add(address.AbsoluteUri); return Task.FromResult(works); };
        await Click("Recipes");
        await Click(Curry.Name);
        await Picture("links");
        var text = All<NotesText>().Single();

        Point At(string what) => All<NotesText>().Single() is var t ? t.TranslatePoint(t.TextLayout.HitTestTextPosition(notes.IndexOf(what, StringComparison.Ordinal) + 2).Center, _window)!.Value : default;
        async Task Tap(string what, bool mouse)
        {
            var at = At(what);
            if (mouse)
            {
                _window.MouseMove(at);
                _window.MouseDown(at, Avalonia.Input.MouseButton.Left);
                _window.MouseUp(at, Avalonia.Input.MouseButton.Left);
            }
            else
            {
                var finger = _window.TouchBegin(at);
                _window.TouchEnd(finger, at);
            }
            await Settle();
        }
        await Tap("From", true);
        await Tap("Less salt", false);
        Assert.Empty(opened);
        await Tap("https", true);
        // The long one goes on in the next line.
        await Tap("behind-it", false);
        await Tap("www", false);
        Assert.Equal(["https://example.com/curry-with-a-rather-long-name/and-something-behind-it", "https://example.com/curry-with-a-rather-long-name/and-something-behind-it", "https://www.example.org/"], opened);

        // Copying. The menu is the text's own, so it is not in Ui.LastMenu.
        async Task<string?> Copied()
        {
            var menu = (MenuFlyout)All<NotesText>().Single().ContextFlyout!;
            Assert.True(menu.IsOpen);
            ((MenuItem)menu.Items[0]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Hide();
            await Settle();
            return await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(_window.Clipboard!);
        }
        async Task<string?> Hold(string what, string? dragTo = null)
        {
            var finger = _window.TouchBegin(At(what));
            await Until(() => text.SelectedText != "");
            if (dragTo is not null)
                for (var i = 1; i <= 5; i++) _window.TouchMove(finger, At(what) + (At(dragTo) - At(what)) * i / 5);
            if (dragTo is not null) await Picture("selected");
            _window.TouchEnd(finger, At(dragTo ?? what));
            await Settle();
            return await Copied();
        }
        opened.Clear();
        Assert.Equal("https://example.com/curry-with-a-rather-long-name/and-something-behind-it", await Hold("behind-it"));
        Assert.Equal("Less salt next", await Hold("Less", "next"));
        Assert.Equal("www.example.org. Less salt", await Hold("salt", "www"));

        _window.MouseDown(At("Less") - new Point(2, 0), Avalonia.Input.MouseButton.Left);
        _window.MouseMove(At("next"), Avalonia.Input.RawInputModifiers.LeftMouseButton);
        _window.MouseUp(At("next"), Avalonia.Input.MouseButton.Left);
        Assert.Contains("salt", text.SelectedText);
        _window.MouseDown(At("www"), Avalonia.Input.MouseButton.Left);
        _window.MouseUp(At("www"), Avalonia.Input.MouseButton.Left);
        Assert.Equal(["https://www.example.org/"], opened);
        _window.MouseDown(At("www"), Avalonia.Input.MouseButton.Right);
        _window.MouseUp(At("www"), Avalonia.Input.MouseButton.Right);
        await Settle();
        Assert.Equal("www.example.org", await Copied());

        // The page still scrolls when the finger starts on the notes.
        _window.Height = 500;
        await Settle();
        var view = All<ScrollViewer>().First(v => v.Tag is RecipePage);
        view.Offset = new(0, 40);
        await Settle();
        var (before, from) = (view.Offset.Y, At("From"));
        var swipe = _window.TouchBegin(from);
        for (var i = 1; i <= 6; i++) _window.TouchMove(swipe, from + new Point(0, 5 * i));
        _window.TouchEnd(swipe, from + new Point(0, 30));
        await Settle();
        Assert.True(view.Offset.Y < before - 5, $"{before} to {view.Offset.Y}");
        Assert.Equal("", text.SelectedText);
        Assert.Single(opened);

        works = false;
        view.Offset = new(0, 1e6);
        await Settle();
        await Tap("www", true);
        Assert.True(Sees("The link could not be opened"));
    });

    [Fact]
    public Task Keeps_the_screen_on_only_while_a_recipe_is_open() => Run(async () =>
    {
        Fill();
        await Start();
        Assert.False(_platform.ScreenStaysOn);
        await Click("Recipes");
        Assert.False(_platform.ScreenStaysOn);
        await Click(Curry.Name);
        Assert.True(_platform.ScreenStaysOn);
        await Click("Change recipe");
        Assert.False(_platform.ScreenStaysOn);
        await Click("Cancel");
        Assert.True(_platform.ScreenStaysOn);
        await Click("Back");
        Assert.False(_platform.ScreenStaysOn);
    });

    [Fact]
    public Task Shows_shop_sizes_and_lets_the_user_correct_them() => Run(async () =>
    {
        Fill();
        _store.Apply(new ChangeSet
        {
            ShopItems = [new() { Name = "Coconut milk", Unit = "ml", Sizes = [400] }, new() { Name = "Chicken breast", Unit = "g", Sizes = [300, 500] }, new() { Name = "Onion", Sizes = [1] },
                new() { Name = "Rice", Unit = "g", Sizes = [1000] }, new() { Name = "Tortilla", Sizes = [6, 8] }, new() { Name = "Hummus", Unit = "g", Sizes = [200] }],
        });
        await Start();
        await Click("Shopping");
        Assert.True(Sees("Needs 180 g") && Sees("1 kg"));
        await Picture("shop-sizes");
        await Click("Chicken breast 500 g, to buy");
        await Until(() => _store.State.Marks.Any(m => m.CheckedAmount == 500));

        await Pick("Change or remove Rice", "Shop sizes");
        await Type("Sizes", "a bag");
        await Click("Save");
        Assert.True(Sees("Write each size like"));
        await Type("Sizes", "0,5 kg\r\n2 kg");
        await Picture("shop-size-edit");
        await ClickAndSave("Save");
        Assert.Equal([500m, 2000m], _store.State.ShopItem("rice")!.Sizes);
        Assert.True(_store.State.ShopItem("rice")!.ByHand && Sees("500 g"));

        await Pick("Change or remove Spinach", "Shop sizes");
        await Type("Sizes", "1");
        await Type("Weight of one piece", "125 g");
        await ClickAndSave("Save");
        Assert.True(Sees("Needs 1.6"));
        await Pick("Change or remove Spinach", "Shop sizes");
        await ClickAndSave("Forget the sizes");
        Assert.Null(_store.State.ShopItem("Spinach"));
    });

    [Fact]
    public Task Marks_things_that_are_never_bought() => Run(async () =>
    {
        Fill();
        await Start();
        await Click("Shopping");
        await Pick("Change or remove Salt", "Never buy this");
        await Until(() => !All<Button>().Any(b => NameOf(b).StartsWith("Salt")));
        Assert.Equal(["Salt"], _store.State.DontBuy);
        await Click("Things you never buy");
        await Type("Name of an ingredient", "onion");
        await ClickAndSave("Add");
        await Picture("dont-buy");
        await ClickAndSave("Buy Salt again");
        Assert.Equal(["onion"], _store.State.DontBuy);
        await Click("Back");
        await Picture("shopping-dont-buy");
        Assert.True(Sees("Salt") && !Sees("Onion"));
        await Click("Recipes");
        await Click(Curry.Name);
        Assert.True(Sees("Not on the shopping list"));
        await Picture("recipe-dont-buy");
    });

    [Fact]
    public Task Saves_a_recipe_and_keeps_typing_when_the_plan_changes() => Run(async () =>
    {
        await Start();
        await Click("Recipes");
        await Click("New recipe");
        await Type("Name", "Lentil stew");
        await Type("Ingredients", "250 g red lentils\n1 1/2 onions\n2 tbsp oil\nsalt");
        Fill();
        await _model.RefreshAsync();
        await Settle();
        await Type("Portions", "many");
        await Click("Save");
        Assert.True(Sees("whole number"));
        await Type("Portions", "4");
        await ClickAndSave("Save");
        var r = _store.State.Recipes.Single(x => x.Name == "Lentil stew");
        Assert.Equal([new("red lentils", 250, "g"), new("onions", 1.5m), new("oil", 2, "tbsp"), new("salt")], r.Ingredients);
        Assert.True(Sees("Lentil stew") && Sees("Tomato soup"));
    });

    [Fact]
    public Task Repeats_a_change_when_someone_else_was_first() => Run(async () =>
    {
        Fill();
        await Start();
        _store.Apply(new ChangeSet { ShoppingDays = [new(Guid.NewGuid(), Monday.AddDays(6))] });
        await Click("Recipes");
        Assert.True(await _model.ChangeAsync(s => new() { DeleteMeals = [s.Meals[0].Id] }));
        Assert.Equal((3, 7), (_store.State.ShoppingDays.Count, _store.State.Meals.Count));
    });

    [Fact]
    public Task Says_when_a_new_version_is_out() => Run(async () =>
    {
        await Start();
        _platform.Newer = "9.0.0";
        await _shell.CheckForUpdateAsync();
        await Settle();
        Assert.True(Sees("Version 9.0.0 is available"));
        Find("Install the update");
        await Picture("update");
    });

    [Theory]
    [InlineData("v1.2.0", "1.1.9.0", true)]
    [InlineData("v1.2.0", "1.2.0.0", false)]
    [InlineData("1.10.0", "1.9.0.0", true)]
    [InlineData("nonsense", "1.0.0.0", false)]
    public void Compares_versions(string tag, string current, bool newer) => Assert.Equal(newer, Updates.IsNewer(tag, Version.Parse(current)));

    [Theory]
    [InlineData("450 g chicken", "chicken", 450.0, "g")]
    [InlineData("1,5 kg potatoes", "potatoes", 1.5, "kg")]
    [InlineData("400ml coconut milk", "coconut milk", 400.0, "ml")]
    [InlineData("½ onion", "onion", 0.5, "")]
    [InlineData("2½ red peppers", "red peppers", 2.5, "")]
    [InlineData("1 1/2 cups", "cups", 1.5, "")]
    [InlineData("salt", "salt", null, "")]
    public void Reads_an_ingredient_line(string line, string name, double? amount, string unit)
    {
        var i = IngredientLine.Parse(line)!;
        Assert.Equal((name, (decimal?)amount, unit), (i.Name, i.Amount, i.Unit));
        Assert.Equal(i, IngredientLine.Parse(IngredientLine.Format(i)));
    }
}
