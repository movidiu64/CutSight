using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

/// <summary>The part of a lathe, in place of the stock of a mill.</summary>
internal sealed partial class ToolpathRenderer
{
    private TurnedMesh? _turnedMesh;
    private TurnedStock? _turned, _rest;
    private TurnedMesh? _restMesh;
    private bool _cutAway;
    private byte[] _moveOperations = [];
    private Toolpath? _turnedPath;
    private readonly List<TurnedMesh> _retiredTurned = [];

    /// <summary>The turned part shown now (null when hidden, or for a mill).</summary>
    public TurnedStock? Turned => _turned;

    /// <summary>The comparison the turned part is coloured by; null for the colours of the operations.</summary>
    public TurnedComparison? TurnedComparison { get; private set; }

    /// <summary>Shows a turned part (null hides it), whole or with a quarter cut away. The same one passed again is only drawn as it is by then.</summary>
    /// <param name="comparison">Made with this part as it is now; null for the colours of the operations.</param>
    public void SetTurned(TurnedStock? stock, bool cutAway, TurnedComparison? comparison = null, double tolerance = 0)
    {
        if (ReferenceEquals(stock, _turned) && cutAway == _cutAway && ReferenceEquals(comparison, TurnedComparison))
            return;
        (_turned, _cutAway, TurnedComparison) = (stock, cutAway, comparison);
        if (comparison is not null)
            ComparisonTolerance = tolerance;
        MakeTurned();
    }

    /// <summary>The bar that stays in the main spindle of a lathe once the part is cut off; null for none.</summary>
    public TurnedStock? Rest
    {
        get => _rest;
        set
        {
            if (ReferenceEquals(value, _rest))
                return;
            _rest = value;
            MakeRest();
        }
    }

    private void MakeRest()
    {
        if (_restMesh is { IsOnCard: true })
            _retiredTurned.Add(_restMesh);
        _restMesh = _rest is null || _turnedPath is null ? null : new TurnedMesh(_rest, _turnedPath, Origin, _cutAway, ColourOf);
    }

    private void MakeTurned()
    {
        MakeRest(); // its section and colours go along
        if (_turnedMesh is { IsOnCard: true })
            _retiredTurned.Add(_turnedMesh); // freed in Render, where the GL context is current
        _turnedMesh = _turned is null || _turnedPath is null ? null : new TurnedMesh(_turned, _turnedPath, Origin, _cutAway, ColourOf,
            TurnedComparison?.Faces.Select(f => (f.Face, ColourOf(f.Match, f.Off))).ToList(), TurnedComparison?.Patches?.Select(p => (p.Patch, ColourOf(p.Match, p.Off))).ToList());
    }

    private Rgb ColourOf(TurnedMatch match, double off) => match == TurnedMatch.None ? StockColour
        : StockMesh.CompareColour(match switch { TurnedMatch.TooDeep => -Math.Max(off, 1.001 * ComparisonTolerance), TurnedMatch.Left => Math.Max(off, 1.001 * ComparisonTolerance), _ => 0 }, ComparisonTolerance);

    private Rgb ColourOf(int move) => move >= 0 && move < _moveOperations.Length ? _operationColours[_moveOperations[move]] : StockColour;

    private void DrawPart()
    {
        _stockMesh?.Draw();
        if (_turnedMesh is not null)
        {
            _meshShader!.Set("uOffset", new Vector3(0, 0, (float)Places.Part));
            _turnedMesh.Draw();
        }
        if (_restMesh is not null)
        {
            _meshShader!.Set("uOffset", new Vector3(0, 0, (float)Places.Main));
            _restMesh.Draw();
        }
    }
}
