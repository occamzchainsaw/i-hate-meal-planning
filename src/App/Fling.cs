using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace MealPlanning.App;

/// <summary>
/// Lets a page coast after a flick just as far and as long as Android's own apps do, with the formula from Android's OverScroller.
/// Avalonia's own coasting goes on for seconds after even a small flick, and cannot be adjusted.
/// </summary>
sealed class Fling
{
    const double Friction = 0.015 * 9.80665 * 39.37 * 160 * 0.84, Bend = 0.35;
    static readonly double Slowing = Math.Log(0.78) / Math.Log(0.9);

    readonly ScrollViewer _view;
    int _gesture;
    bool _running;
    double _speed, _from, _distance, _seconds;
    object? _page;
    readonly Stopwatch _time = new();

    Fling(ScrollViewer view) => _view = view;

    public static void Use(ScrollViewer view)
    {
        var f = new Fling(view);
        view.AddHandler(InputElement.ScrollGestureInertiaStartingEvent, f.OnReleased, handledEventsToo: true);
        view.AddHandler(InputElement.ScrollGestureEvent, f.OnCoasting, handledEventsToo: true);
        view.AddHandler(InputElement.PointerPressedEvent, (_, _) => f._running = false, RoutingStrategies.Tunnel, true);
        view.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => f._running = false, RoutingStrategies.Tunnel, true);
    }

    /// <summary>How far and how long a page coasts. Speed is per second, both in Avalonia's units, which on Android are dp.</summary>
    public static (double Distance, double Seconds) Of(double speed)
    {
        if (speed == 0) return default;
        var l = Math.Log(Bend * Math.Abs(speed) / Friction);
        return (Math.Sign(speed) * Friction * Math.Exp(Slowing / (Slowing - 1) * l), Math.Exp(l / (Slowing - 1)));
    }

    /// <summary>The part of the distance covered after a part of the time, both from 0 to 1.</summary>
    public static double Progress(double time)
    {
        if (time <= 0) return 0;
        if (time >= 1) return 1;
        double low = 0, high = 1, x = 0.5;
        for (var i = 0; i < 30; i++)
        {
            x = (low + high) / 2;
            if (3 * x * (1 - x) * ((1 - x) * 0.5 * Bend + x * Bend) + x * x * x > time) high = x;
            else low = x;
        }
        return 3 * x * (1 - x) * ((1 - x) * 0.5 + x) + x * x * x;
    }

    void OnReleased(object? sender, ScrollGestureInertiaStartingEventArgs e)
    {
        // A box with several lines of text scrolls by itself.
        if ((e.Source as Control)?.TemplatedParent != _view) return;
        (_gesture, _speed, _from, _page) = (e.Id, e.Inertia.Y, _view.Offset.Y, _view.Tag);
        _time.Restart();
    }

    /// <summary>Avalonia's first step after the finger is lifted. It ends here, and this class takes over.</summary>
    void OnCoasting(object? sender, ScrollGestureEventArgs e)
    {
        if (e.Id != _gesture) return;
        _gesture = 0;
        e.ShouldEndScrollGesture = true;
        (_distance, _seconds) = Of(_speed);
        _running = true;
        Step();
    }

    void Step()
    {
        if (!_running) return;
        if (!ReferenceEquals(_page, _view.Tag) || TopLevel.GetTopLevel(_view) is not { } top) { _running = false; return; }
        var time = _seconds == 0 ? 1 : _time.Elapsed.TotalSeconds / _seconds;
        var y = _from + _distance * Progress(time);
        var end = Math.Max(0, _view.Extent.Height - _view.Viewport.Height);
        _view.Offset = new(_view.Offset.X, Math.Clamp(y, 0, end));
        _running = time < 1 && y >= 0 && y <= end;
        if (_running) top.RequestAnimationFrame(_ => Step());
    }
}
