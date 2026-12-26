namespace CutSight.Desktop;

/// <summary>Which of Ctrl, Shift and Alt are held. Avalonia says it only with each press and move, so the last one is kept here.</summary>
internal static class Keyboard
{
    public static KeyModifiers Modifiers { get; private set; }

    /// <summary>Listens to all that is pressed and moved in <paramref name="root"/>, before anything in it does.</summary>
    public static void Watch(Control root)
    {
        const RoutingStrategies first = RoutingStrategies.Tunnel;
        root.AddHandler(InputElement.KeyDownEvent, (_, e) => Modifiers = e.KeyModifiers | Of(e.Key), first, handledEventsToo: true);
        root.AddHandler(InputElement.KeyUpEvent, (_, e) => Modifiers = e.KeyModifiers & ~Of(e.Key), first, handledEventsToo: true);
        root.AddHandler(InputElement.PointerPressedEvent, (_, e) => Modifiers = e.KeyModifiers, first, handledEventsToo: true);
        root.AddHandler(InputElement.PointerReleasedEvent, (_, e) => Modifiers = e.KeyModifiers, first, handledEventsToo: true);
        root.AddHandler(InputElement.PointerMovedEvent, (_, e) => Modifiers = e.KeyModifiers, first, handledEventsToo: true);
    }

    private static KeyModifiers Of(Key key) => key switch
    {
        Key.LeftShift or Key.RightShift => KeyModifiers.Shift,
        Key.LeftCtrl or Key.RightCtrl => KeyModifiers.Control,
        Key.LeftAlt or Key.RightAlt => KeyModifiers.Alt,
        _ => KeyModifiers.None,
    };
}
