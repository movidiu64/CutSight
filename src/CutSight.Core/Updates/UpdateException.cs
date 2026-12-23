namespace CutSight.Core.Updates;

/// <summary>A download that is not what the release says.</summary>
public sealed class UpdateException(LocalText text) : Exception(text.English), IHasText
{
    public LocalText Text => text;
}
