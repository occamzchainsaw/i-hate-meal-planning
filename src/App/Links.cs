using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace MealPlanning.App;

/// <summary>Finds web addresses in text the user wrote and opens them in the browser.</summary>
static partial class Links
{
    /// <summary>With https:// or www. in front, or just a site and something behind it, such as example.com/soup.</summary>
    [GeneratedRegex(@"(?<![\w@./-])(?:https?://[^\s<>""]+|www\.[^\s<>""]+|(?:[a-z0-9-]+\.)+[a-z]{2,}/[^\s<>""]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();

    public static IReadOnlyList<(int Start, int Length, Uri Address)> Find(string text)
    {
        var found = new List<(int, int, Uri)>();
        foreach (Match m in Pattern().Matches(text))
        {
            var link = m.Value;
            // The end of a sentence or of a bracket around the link is not part of it. Brackets inside it are.
            while (link.Length > 0 && (".,;:!?'*_]".Contains(link[^1]) || link[^1] == ')' && link.Count(c => c == ')') > link.Count(c => c == '('))) link = link[..^1];
            if (Uri.TryCreate(link.Contains("://") ? link : "https://" + link, UriKind.Absolute, out var address) && address.Host.Contains('.')) found.Add((m.Index, link.Length, address));
        }
        return found;
    }
}

/// <summary>
/// Text that can be selected and copied, with links that open when tapped. With a mouse it works as everywhere.
/// On a phone, where Avalonia would select instead of scroll, holding selects a word or a whole link, dragging on selects more.
/// </summary>
sealed class NotesText : SelectableTextBlock
{
    readonly string _text;
    readonly Action<Uri> _open;
    readonly IReadOnlyList<(int Start, int Length, Uri Address)> _links;
    readonly MenuFlyout _menu = new();
    Point _pressed;
    /// <summary>The word or link that was held, while the finger is still down.</summary>
    (int Start, int End)? _held;
    bool _wasHeld;
    string _toCopy = "";

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public NotesText(string text, Action<Uri> open)
    {
        (_text, _open, _links) = (text, open, Links.Find(text));
        (FontSize, Foreground, TextWrapping, Background) = (15, Ui.Ink, TextWrapping.Wrap, Brushes.Transparent);
        SelectionBrush = Ui.Marked;
        var at = 0;
        foreach (var (start, length, _) in _links)
        {
            if (start > at) Inlines!.Add(new Run(text[at..start]));
            Inlines!.Add(new Run(text.Substring(start, length)) { Foreground = Ui.Blue, TextDecorations = Avalonia.Media.TextDecorations.Underline });
            at = start + length;
        }
        if (at < text.Length) Inlines!.Add(new Run(text[at..]));

        var copy = new MenuItem { Header = "Copy", MinHeight = 44, FontSize = 15 };
        copy.Click += (_, _) => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(_toCopy);
        _menu.Items.Add(copy);
        // While this is open the text keeps its selection.
        ContextFlyout = _menu;
        AddHandler(ContextRequestedEvent, OnMenu, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Holding += OnHolding;
        Tapped += (_, e) => { if (!_wasHeld && SelectionStart == SelectionEnd && LinkAt(Hit(e.GetPosition(this))) is { } link) _open(link.Address); };
    }

    /// <summary>The character at a point, or -1 beside the text.</summary>
    int Hit(Point p) => TextLayout.HitTestPoint(p) is { IsInside: true } hit ? hit.TextPosition : -1;

    (int Start, int Length, Uri Address)? LinkAt(int i) => _links.Where(l => i >= l.Start && i < l.Start + l.Length).Select(l => ((int, int, Uri)?)l).FirstOrDefault();

    (int Start, int End) WordAt(Point p)
    {
        var i = Math.Min(TextLayout.HitTestPoint(p).TextPosition, _text.Length - 1);
        while (i > 0 && char.IsWhiteSpace(_text[i])) i--;
        if (LinkAt(i) is { } link) return (link.Start, link.Start + link.Length);
        var (start, end) = (i, i);
        while (start > 0 && !char.IsWhiteSpace(_text[start - 1])) start--;
        while (end < _text.Length && !char.IsWhiteSpace(_text[end])) end++;
        return (start, end);
    }

    void Select((int Start, int End) range) => (SelectionStart, SelectionEnd) = range;

    static bool IsMouse(PointerEventArgs e) => e.Pointer.Type == PointerType.Mouse;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        (_held, _wasHeld) = (null, false);
        if (IsMouse(e)) { base.OnPointerPressed(e); return; }
        _pressed = e.GetPosition(this);
        ClearSelection();
    }

    void OnHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started || _text.Length == 0) return;
        e.Handled = true;
        _wasHeld = true;
        _held = WordAt(_pressed);
        Focus();
        Select(_held.Value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (IsMouse(e))
        {
            base.OnPointerMoved(e);
            if (LinkAt(Hit(e.GetPosition(this))) is null) ClearValue(CursorProperty);
            else Cursor = new Cursor(StandardCursorType.Hand);
            return;
        }
        if (_held is not { } held) return;
        // Otherwise the page would start to scroll.
        e.PreventGestureRecognition();
        var (start, end) = WordAt(e.GetPosition(this));
        Select((Math.Min(held.Start, start), Math.Max(held.End, end)));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (IsMouse(e)) { base.OnPointerReleased(e); return; }
        if (_held is null) return;
        _held = null;
        _toCopy = Selected;
        _menu.ShowAt(this, true);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _held = null;
    }

    string Selected => _text[Math.Min(SelectionStart, SelectionEnd)..Math.Max(SelectionStart, SelectionEnd)];

    /// <summary>The right mouse button: copies what is selected, or the link under it.</summary>
    void OnMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (SelectionStart == SelectionEnd && e.TryGetPosition(this, out var p) && LinkAt(Hit(p)) is { } link) Select((link.Start, link.Start + link.Length));
        _toCopy = Selected;
        if (_toCopy == "") e.Handled = true;
    }
}
