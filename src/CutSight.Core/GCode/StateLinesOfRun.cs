using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

public sealed partial class Interpreter
{
    // Which line set each modal state, for a click on it in the readout of the machine.
    private sealed partial class State
    {
        private readonly record struct States(int Motion, int Cycle, double Feed, double Speed, SpindleTurn Turn, int Tool, int? Offset,
            bool LengthOn, int Length, CutterCompensation Compensation, Plane Plane, bool Absolute, int Work, string? Condition);

        private StateLines _setAt = StateLines.None;
        private States? _states; // null before the first block: what the control starts with was set by no line
        private Block? _block;

        private States Now => new(Motion, Cycle, Feed, Spindle, Turn, Tool, ActiveD, LengthOn, LengthRegister, Compensation, Plane, Absolute, WorkCode, Condition);

        /// <summary>For a move: one that is not of the motion in force (G28, a retract) is set by its own line.</summary>
        private StateLines SetAtOf(Move move) =>
            Cycle > 0 || (move.IsArc ? Motion is MotionCw or MotionCcw : Motion == (move.IsRapid ? MotionRapid : MotionLinear)) || _block is null
                ? _setAt : _setAt with { Motion = _block.Line };

        public void BeginStates(Block block)
        {
            _states ??= Now;
            _block = block;
        }

        /// <summary>After a block, and at each of its moves: what it changed, and what it names again without a change, is of its line.</summary>
        public void NoteStates()
        {
            if (_block is not { } block || _states is not { } before || block.IsProgramDelimiter || block.Unsupported || (block.BlockDelete && BlockSkip))
                return;
            var now = Now;
            // G04 F, G10 P R and the arguments of a macro call are other things than the states of these letters.
            bool other = block.Words.Any(w => w.Letter == 'G' && w.Expression is null && w.Value is 4 or 10 or 65 or 66);
            var at = _setAt;
            foreach (var w in block.Words)
            {
                double v = w.Expression is null ? w.Value : double.NaN;
                switch (w.Letter)
                {
                    case 'G':
                        if (Math.Abs(v * 10 - now.Motion) < 0.01 || (now.Cycle > 0 && Math.Abs(v * 10 - now.Cycle) < 0.01))
                            at = at with { Motion = block.Line };
                        else if (v is 17 or 18 or 19)
                            at = at with { Plane = block.Line };
                        else if (v is 40 or 41 or 42)
                            at = at with { Compensation = block.Line };
                        else if (v is 43 or 44 or 49)
                            at = at with { Length = block.Line };
                        else if (v is (>= 54 and < 60) or 154 or (>= 110 and <= 129))
                            at = at with { Work = block.Line };
                        else if (v is 90 or 91)
                            at = at with { Distance = block.Line };
                        break;
                    case 'M' when v is 3 or 4 or 5:
                        at = at with { Spindle = block.Line };
                        break;
                    case 'M' when v is 6:
                    case 'T' when v == now.Tool:
                        at = at with { Tool = block.Line };
                        break;
                    case 'F' when !other:
                        at = at with { Feed = block.Line };
                        break;
                    case 'S' when !other && v == now.Speed:
                        at = at with { Speed = block.Line };
                        break;
                    case 'D' when !other && v == now.Offset:
                        at = at with { Offset = block.Line };
                        break;
                    case 'H' when !other && IsWire && v == now.Offset:
                        at = at with { Offset = block.Line };
                        break;
                    case 'H' when !other && !IsWire && v == now.Length:
                        at = at with { Length = block.Line };
                        break;
                }
            }
            if (now != before)
            {
                at = new StateLines(
                    Changed(now.Motion != before.Motion || now.Cycle != before.Cycle, at.Motion),
                    Changed(now.Feed != before.Feed, at.Feed),
                    Changed(now.Speed != before.Speed, at.Speed),
                    Changed(now.Turn != before.Turn, at.Spindle),
                    Changed(now.Tool != before.Tool, at.Tool),
                    Changed(now.Offset != before.Offset, at.Offset),
                    Changed(now.LengthOn != before.LengthOn || now.Length != before.Length, at.Length),
                    Changed(now.Compensation != before.Compensation, at.Compensation),
                    Changed(now.Plane != before.Plane, at.Plane),
                    Changed(now.Absolute != before.Absolute, at.Distance),
                    Changed(now.Work != before.Work, at.Work),
                    Changed(now.Condition != before.Condition, at.Condition));
            }
            _states = now;
            if (at != _setAt)
                _setAt = at;

            int Changed(bool changed, int line) => changed ? block.Line : line;
        }
    }
}
