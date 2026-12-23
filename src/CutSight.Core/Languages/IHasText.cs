namespace CutSight.Core.Languages;

/// <summary>An exception whose message can be translated.</summary>
public interface IHasText
{
    LocalText Text { get; }
}

public static class ExceptionTexts
{
    /// <summary>What an exception says, in the language chosen when it has it. Those of .NET come as they are.</summary>
    public static LocalText Reason(this Exception exception) =>
        exception is IHasText { Text: var text } ? text : LocalText.Format("{0}", exception.Message);
}
