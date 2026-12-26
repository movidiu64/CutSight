using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>A program as it was read, with the stock it is cut from.</summary>
internal sealed record LoadedProgram(string? Path, string Text, Toolpath Toolpath, ToolpathTimeline Timeline, StockBox? Stock)
{
    public static LoadedProgram Empty { get; } = new(null, "", Toolpath.Empty, new ToolpathTimeline(Toolpath.Empty), null);

    /// <summary>Reads a program for a control (<see cref="ControlCatalog"/>), with the stock given or the one the program is made for.</summary>
    public static LoadedProgram Read(string text, string? path, string control, StockBox? stock, CancellationToken cancel)
    {
        var (dialect, machine) = ControlCatalog.All[control];
        Toolpath toolpath;
        try
        {
            toolpath = Interpreter.Run(text, new InterpreterOptions { Dialect = dialect, Machine = machine, CancellationToken = cancel });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            toolpath = Toolpath.Failed($"The program could not be read: {ex.Message}"); // a fault of the interpreter does not close the window
        }
        return new(path, text, toolpath, new ToolpathTimeline(toolpath, toolpath.RapidFeedRate), stock ?? StockBox.Automatic(toolpath));
    }
}

/// <summary>What is left of the stock: at a moment of the program, and at its end.</summary>
internal sealed class CutStock(LoadedProgram program)
{
    private MaterialSimulation? _milled;
    private TurnedSimulation? _turned;

    public Heightmap? Milled { get; private set; }

    public TurnedStock? Turned { get; private set; }

    /// <summary>The bar that stays in the main chuck, once the part has gone over to the second spindle.</summary>
    public TurnedStock? Rest { get; private set; }

    /// <summary>The finished part. Takes a while: not on the thread of the window.</summary>
    public static CutStock Finished(LoadedProgram program, CancellationToken cancel)
    {
        var cut = new CutStock(program);
        if (program.Stock is not { } stock)
            return cut;
        if (program.Toolpath.IsTurning)
            cut.Turned = TurnedSimulation.Run(program.Toolpath, stock, cancel).Result;
        else
            cut.Milled = MaterialSimulation.Run(program.Toolpath, stock, StockGrid.Automatic(program.Toolpath, stock), cancel).Result;
        return cut;
    }

    public void AdvanceTo(TimelinePosition at)
    {
        if (program.Stock is not { } stock || at.MoveIndex < 0)
            return;
        if (program.Toolpath.IsTurning)
        {
            _turned ??= new TurnedSimulation(program.Toolpath, stock);
            _turned.AdvanceTo(at.MoveIndex, at.Fraction);
            (Turned, Rest) = (_turned.Current, _turned.Rest);
            return;
        }
        _milled ??= new MaterialSimulation(program.Toolpath, stock, StockGrid.Automatic(program.Toolpath, stock));
        _milled.AdvanceTo(at.MoveIndex, at.Fraction, at.Swing);
        Milled = _milled.Current;
    }
}
