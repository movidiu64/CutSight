namespace CutSight.Desktop;

/// <summary>The mouse pointers of the viewer, made once.</summary>
internal static class Cursors
{
    public static readonly Cursor Hand = new(StandardCursorType.Hand), Cross = new(StandardCursorType.Cross), SizeAll = new(StandardCursorType.SizeAll), Wait = new(StandardCursorType.Wait);
}
