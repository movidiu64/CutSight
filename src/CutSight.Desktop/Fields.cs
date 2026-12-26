namespace CutSight.Desktop;

/// <summary>What the fields of the viewer need besides what a TextBox does.</summary>
public static class Fields
{
    /// <summary>
    /// The text of a field changed, told at once. TextBox.TextChanged comes later, when the code that wrote the text is no longer there to
    /// say that it was not typed.
    /// </summary>
    public static readonly RoutedEvent<RoutedEventArgs> TypedEvent = RoutedEvent.Register<RoutedEventArgs>("Typed", RoutingStrategies.Bubble, typeof(Fields));

    static Fields() => TextBox.TextProperty.Changed.AddClassHandler<TextBox>((field, _) => field.RaiseEvent(new RoutedEventArgs(TypedEvent)));

    public static void AddTypedHandler(Interactive field, EventHandler<RoutedEventArgs> handler) => field.AddHandler(TypedEvent, handler);

    public static void RemoveTypedHandler(Interactive field, EventHandler<RoutedEventArgs> handler) => field.RemoveHandler(TypedEvent, handler);

    public static void WhenTyped(this TextBox field, Action changed) => field.AddHandler(TypedEvent, (_, _) => changed());

    /// <summary>What is written in a field, never null.</summary>
    public static string Written(this TextBox field) => field.Text ?? "";

    /// <summary>What is typed in this field comes in capitals.</summary>
    public static void TypeCapitals(this TextBox field) =>
        field.AddHandler(InputElement.TextInputEvent, (_, e) => e.Text = e.Text?.ToUpperInvariant(), RoutingStrategies.Tunnel);
}
