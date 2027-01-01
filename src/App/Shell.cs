using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MealPlanning.App.Pages;
using MealPlanning.Core;

namespace MealPlanning.App;

/// <summary>One screen. It is drawn again from the plan whenever something changes, so it keeps only what the user is typing.</summary>
abstract class Page
{
    public Shell Shell { get; set; } = null!;
    public Vector Offset { get; set; }
    /// <summary>Where to scroll to when the page first opens.</summary>
    public Control? StartAt { get; protected set; }
    public bool Shown { get; set; }

    protected AppModel Model => Shell.Model;
    protected PlanState Plan => Shell.Model.Plan;
    /// <summary>The tests set their own time.</summary>
    public static Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    protected static DateOnly Today => DateOnly.FromDateTime(Clock());
    protected static DateTimeOffset Now => new(Clock());

    public abstract string Title { get; }
    public virtual string Subtitle => "";
    public abstract Control Body();
    /// <summary>Replaces the title bar.</summary>
    public virtual Control? Header() => null;
    /// <summary>Stays at the bottom while the page scrolls.</summary>
    public virtual Control? Bar() => null;
    /// <summary>True while the user is typing, so changes from elsewhere do not redraw the page under their hands.</summary>
    public virtual bool Typing => false;
    /// <summary>Uses the whole window on a computer.</summary>
    public virtual bool FullWidth => false;
    /// <summary>For pages that are read without touching the phone.</summary>
    public virtual bool KeepsScreenOn => false;

    protected void Redraw() => Shell.Draw();
    protected void Open(Page page) => Shell.Push(page);
    protected void Close() => Shell.Pop();

    protected async void Save(Func<PlanState, ChangeSet> change, Action? then = null)
    {
        if (await Model.ChangeAsync(change)) then?.Invoke();
    }

    protected static Control Gone() => Ui.Text("This is no longer on the plan.", color: Ui.Muted);
}

/// <summary>The frame around the pages: title, messages and the tabs.</summary>
sealed class Shell : UserControl
{
    const double WideFrom = 900;

    readonly IPlatform _platform;
    readonly Stack<Page> _pages = new();
    readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly DispatcherTimer _timer;
    TopLevel? _top;
    string? _update;
    int? _progress;

    public Shell(AppModel model, IPlatform platform)
    {
        Model = model;
        _platform = platform;
        Background = Ui.Ground;
        UseColours();
        Fling.Use(_scroll);
        _timer = new(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => _ = Model.RefreshAsync());
        GoTo(Home());
    }

    public AppModel Model { get; }
    public bool Wide { get; private set; }
    public string? UpdateVersion => _update;

    Page Home() => Model.Connection is null ? new ConnectPage() : new WeekPage();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        var wide = e.NewSize.Width >= WideFrom;
        if (wide == Wide) return;
        Wide = wide;
        Draw();
    }

    // Android can throw a view away and make a new one, so everything started here is stopped again.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Model.Changed += OnModelChanged;
        _timer.Start();
        _ = Model.RefreshAsync();
        _top = TopLevel.GetTopLevel(this)!;
        _top.BackRequested += OnBack;
        if (_top.InputPane is { } keyboard) keyboard.StateChanged += OnKeyboard;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Model.Changed -= OnModelChanged;
        _timer.Stop();
        if (_top is null) return;
        _top.BackRequested -= OnBack;
        if (_top.InputPane is { } keyboard) keyboard.StateChanged -= OnKeyboard;
        _top = null;
    }

    void OnModelChanged()
    {
        if (!_pages.Peek().Typing || Model.Message is not null) Draw();
    }

    void OnBack(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => e.Handled = Pop();

    /// <summary>Makes room for the phone's keyboard. Android before version 15 does that by itself.</summary>
    void OnKeyboard(object? sender, Avalonia.Controls.Platform.InputPaneStateEventArgs e)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(35)) return;
        Margin = new(0, 0, 0, e.EndRect.Height);
        Dispatcher.UIThread.Post(() => (_top?.FocusManager?.GetFocusedElement() as TextBox)?.BringIntoView(), DispatcherPriority.Loaded);
    }

    public void GoTo(Page root)
    {
        _pages.Clear();
        Push(root);
    }

    public void UseColours() => Application.Current!.RequestedThemeVariant = Model.Colours switch { Colours.Light => ThemeVariant.Light, Colours.Dark => ThemeVariant.Dark, _ => ThemeVariant.Default };

    public void GoHome() => GoTo(Home());

    /// <summary>Opens the browser. The tests put something else here.</summary>
    public static Func<TopLevel, Uri, Task<bool>> Browser { get; set; } = (top, address) => top.Launcher.LaunchUriAsync(address);

    public async void OpenLink(Uri address)
    {
        var opened = false;
        try { opened = _top is not null && await Browser(_top, address); }
        catch (Exception) { }
        if (!opened) Model.Say("The link could not be opened: " + address);
    }

    public void Push(Page page)
    {
        if (_pages.TryPeek(out var current)) current.Offset = _scroll.Offset;
        page.Shell = this;
        _pages.Push(page);
        Model.Say(null);
        Draw();
    }

    /// <summary>Goes back one page. False if there is none.</summary>
    public bool Pop()
    {
        if (_pages.Count < 2) return false;
        _pages.Pop();
        Model.Say(null);
        Draw();
        return true;
    }

    /// <summary>False if GitHub could not be asked. The next start tries again.</summary>
    public async Task<bool> CheckForUpdateAsync()
    {
        try { _update = await _platform.CheckForUpdateAsync(); }
        catch (Exception) { return false; }
        if (_update is not null && !_pages.Peek().Typing) Draw();
        return true;
    }

    async void InstallUpdate()
    {
        _progress = 0;
        Draw();
        try { await _platform.InstallUpdateAsync(p => Dispatcher.UIThread.Post(() => { if (_progress != p) { _progress = p; Draw(); } })); }
        catch (Exception e) { Model.Say("The update did not work: " + e.Message); }
        _progress = null;
        Draw();
    }

    public void Draw()
    {
        if (!_pages.TryPeek(out var page)) return;
        if (page.Shown && ReferenceEquals(_scroll.Tag, page)) page.Offset = _scroll.Offset;

        _platform.KeepScreenOn(page.KeepsScreenOn);
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as TextBox;
        var body = page.Body();
        body.Margin = new(16);
        if (!page.FullWidth || !Wide)
        {
            body.MaxWidth = 640;
            body.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        _scroll.Tag = page;
        _scroll.Content = body;

        var frame = new DockPanel();
        void Add(Control? c, Dock dock)
        {
            if (c is null) return;
            DockPanel.SetDock(c, dock);
            frame.Children.Add(c);
        }
        if (Model.Connection is not null && Wide) Add(Tabs(page), Dock.Top);
        Add(Top(page), Dock.Top);
        foreach (var n in Notices()) Add(n, Dock.Top);
        if (Model.Connection is not null && !Wide && _pages.Count == 1) Add(Tabs(page), Dock.Bottom);
        if (page.Bar() is { } bar)
        {
            bar.MaxWidth = 640;
            Add(new Border { Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = new(0, 1, 0, 0), Padding = new(16, 12), Child = bar }, Dock.Bottom);
        }
        (_scroll.Parent as Panel)?.Children.Remove(_scroll);
        frame.Children.Add(_scroll);
        Content = frame;
        // Keeps the phone's keyboard open when the page is redrawn with the same text box on it.
        if (focused is not null && this.IsVisualAncestorOf(focused)) focused.Focus();

        var first = !page.Shown;
        page.Shown = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_scroll.Tag, page)) return;
            _scroll.UpdateLayout();
            if (first && page.StartAt?.TranslatePoint(default, body) is { } p) page.Offset = new(0, p.Y);
            _scroll.Offset = page.Offset;
        }, DispatcherPriority.Loaded);
    }

    Control Top(Page page)
    {
        var inside = page.Header();
        if (inside is null)
        {
            var title = Ui.Column(0, Ui.Text(page.Title, 20, weight: FontWeight.Bold), page.Subtitle == "" ? null : Ui.Text(page.Subtitle, 14, Ui.Muted));
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new(_pages.Count > 1 ? 0 : 12, 4, 0, 4);
            var row = new DockPanel { MinHeight = 48 };
            if (_pages.Count > 1)
            {
                var back = Ui.Icon(Ui.Back, "Back", () => Pop());
                DockPanel.SetDock(back, Dock.Left);
                row.Children.Add(back);
            }
            row.Children.Add(title);
            inside = row;
        }
        if (Wide && !page.FullWidth) inside.MaxWidth = 640;
        return new Border { Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = new(0, 0, 0, 1), Padding = new(4, 6), Child = inside };
    }

    IEnumerable<Control> Notices()
    {
        static Border Notice(Control c, IBrush back) => new() { Background = back, Padding = new(16, 8), Child = c };
        if (_progress is { } p) yield return Notice(Ui.Text(p < 100 ? $"Downloading the update, {p}%" : "Installing the update", 14, Ui.Blue), Ui.Tint);
        else if (_update is not null) yield return Notice(Ui.Fill(Ui.Text($"Version {_update} is available", 14, Ui.Blue), Ui.Link("Update", InstallUpdate, "Install the update")), Ui.Tint);
        if (Model.Server is { } s && s.ApiVersion != Api.Version)
            yield return Notice(Ui.Text(s.ApiVersion < Api.Version ? "Your server is older than this app. Update the server." : "This app is older than your server. Update the app.", 14, Ui.WarnInk), Ui.Warn);
        if (Model.Message is { } m) yield return Notice(Ui.Fill(Ui.Text(m, 14, Ui.WarnInk), Ui.Link("OK", () => Model.Say(null), "Close message")), Ui.Warn);
        else if (!Model.Online && Model.Connection is not null)
            yield return Notice(Ui.Text(Model.Waiting > 0 ? "No connection. Your shopping list edits will be sent later." : "No connection. You can read everything and edit the shopping list.", 14, Ui.Muted), Ui.Tint);
    }

    Control Tabs(Page page)
    {
        Button Tab(string name, string icon, Func<Page> open, bool on)
        {
            var color = on ? Ui.Blue : Ui.Muted;
            var label = new TextBlock { Text = name, FontSize = Wide ? 15 : 12, Foreground = color, FontWeight = on ? FontWeight.Bold : FontWeight.Medium, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var shape = Ui.Shape(icon, color);
            shape.HorizontalAlignment = HorizontalAlignment.Center;
            var b = Ui.Plain(Wide ? Ui.Row(8, shape, label) : Ui.Column(2, shape, label), () => GoTo(open()), on ? name + ", selected" : name, Wide && on ? Ui.Tint : null);
            b.HorizontalAlignment = Wide ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            b.MinHeight = Wide ? 44 : 56;
            b.Padding = Wide ? new(16, 8) : new(4, 6);
            return b;
        }
        var root = _pages.Last();
        Button[] tabs =
        [
            Tab("Plan", Ui.PlanIcon, () => new WeekPage(), root is WeekPage),
            Tab("Recipes", Ui.RecipeIcon, () => new RecipesPage(), root is RecipesPage),
            Tab("Shopping", Ui.ShoppingIcon, () => new ShoppingPage(), root is ShoppingPage),
            Tab("At home", Ui.HomeIcon, () => new HomePage(), root is HomePage),
            Tab("Settings", Ui.Gear, () => new SettingsPage(), root is SettingsPage),
        ];
        return new Border { Background = Ui.Surface, BorderBrush = Ui.Line, BorderThickness = Wide ? new(0, 0, 0, 1) : new(0, 1, 0, 0), Padding = Wide ? new(16, 6) : default, Child = Wide ? Ui.Row(4, tabs) : Ui.Even(0, tabs) };
    }
}
