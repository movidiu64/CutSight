using CutSight.Core.Machining;

namespace CutSight.App.Rendering;

/// <summary>The part of a lathe, in place of the stock of a mill.</summary>
internal sealed partial class ToolpathRenderer
{
    private TurnedMesh? _turnedMesh;
    private TurnedStock? _turned;
    private bool _cutAway;
    private byte[] _moveOperations = [];
    private readonly List<TurnedMesh> _retiredTurned = [];

    /// <summary>The turned part shown now (null when hidden, or for a mill).</summary>
    public TurnedStock? Turned => _turned;

    /// <summary>Shows a turned part (null hides it), whole or with a quarter cut away. The same one passed again is only drawn as it is by then.</summary>
    public void SetTurned(TurnedStock? stock, bool cutAway)
    {
        if (ReferenceEquals(stock, _turned) && cutAway == _cutAway)
            return;
        (_turned, _cutAway) = (stock, cutAway);
        MakeTurned();
    }

    private void MakeTurned()
    {
        if (_turnedMesh is not null)
            _retiredTurned.Add(_turnedMesh); // freed in Render, where the GL context is current
        _turnedMesh = _turned is null ? null : new TurnedMesh(_turned, Origin, _cutAway, ColourOf);
    }

    private Rgb ColourOf(int move) => move >= 0 && move < _moveOperations.Length ? _operationColours[_moveOperations[move]] : StockColour;

    private void DrawPart()
    {
        _stockMesh?.Draw();
        _turnedMesh?.Draw();
    }
}
