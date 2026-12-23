using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>How a contour formula puts two areas together.</summary>
internal enum ContourOperator
{
    /// <summary><c>|</c>: both areas.</summary>
    Union,

    /// <summary><c>&amp;</c>: what they have in common.</summary>
    Intersection,

    /// <summary><c>\</c>: the first without the second.</summary>
    Without,

    /// <summary><c>^</c>: both without what they have in common.</summary>
    Either,
}

/// <summary>A contour formula as it is written: a designator QC n, or two parts and an operator.</summary>
internal sealed record ContourFormula(int Designator, ContourOperator Operator = default, ContourFormula? Left = null, ContourFormula? Right = null)
{
    private static readonly Regex Token = new(@"\G\s*(?:QC\s*(\d{1,6})|([()|&^\\]))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads "(QC1 | QC2) \ QC3"; null when it is not a formula. Operators beside each other without brackets are read
    /// from left to right; <paramref name="isMixed"/> tells that there were different ones.
    /// </summary>
    public static ContourFormula? Read(string text, out bool isMixed)
    {
        isMixed = false;
        var tokens = new List<(int? Designator, char Sign)>();
        for (int at = 0; at < text.Length;)
        {
            var m = Token.Match(text, at);
            if (!m.Success)
            {
                if (text[at..].Trim().Length > 0)
                    return null;
                break;
            }
            at = m.Index + m.Length;
            tokens.Add(m.Groups[1].Success ? (int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), ' ') : (null, m.Groups[2].Value[0]));
        }
        int next = 0;
        bool mixed = false;
        var formula = tokens.Count > 1000 ? null : Sum(0);
        isMixed = mixed;
        return next == tokens.Count ? formula : null;

        ContourFormula? Sum(int depth)
        {
            var left = Part(depth);
            char before = ' ';
            while (left is not null && next < tokens.Count && tokens[next] is (null, '|' or '&' or '^' or '\\') and var (_, sign))
            {
                next++;
                mixed |= before != ' ' && before != sign;
                before = sign;
                if (Part(depth) is not { } right)
                    return null;
                left = new ContourFormula(0, sign switch
                {
                    '|' => ContourOperator.Union,
                    '&' => ContourOperator.Intersection,
                    '^' => ContourOperator.Either,
                    _ => ContourOperator.Without,
                }, left, right);
            }
            return left;
        }

        ContourFormula? Part(int depth)
        {
            if (next >= tokens.Count || depth > 50)
                return null;
            var (designator, sign) = tokens[next++];
            if (designator is int n)
                return new ContourFormula(n);
            if (sign != '(' || Sum(depth + 1) is not { } inside || next >= tokens.Count || tokens[next++].Sign != ')')
                return null;
            return inside;
        }
    }
}

/// <summary>
/// The area of an SL contour put together by a formula: a subcontour, or two parts and an operator. Each subcontour may
/// have a depth of its own: a pocket ends there; what is taken away (an island) begins there, as its height is measured
/// from the workpiece's surface too.
/// </summary>
internal sealed class ContourRule
{
    /// <summary>Subcontours counted as often as the formula uses them.</summary>
    public const int MaxSize = 200;

    private readonly IReadOnlyList<PlaneCurve>? _curves;
    private readonly double _depth;
    private readonly ContourOperator _operator;
    private readonly ContourRule? _left, _right;

    /// <param name="depth">Below the surface, mm; 0 for the depth of the cycle, or for an island up to the surface.</param>
    public ContourRule(IReadOnlyList<PlaneCurve> curves, double depth) => (_curves, _depth, Size) = (curves, depth, 1);

    public ContourRule(ContourRule left, ContourOperator how, ContourRule right) =>
        (_left, _operator, _right, Size) = (left, how, right, left.Size + right.Size);

    public int Size { get; }

    /// <summary>The subcontours, each one once.</summary>
    public IEnumerable<IReadOnlyList<PlaneCurve>> Contours() =>
        (_curves is not null ? [_curves] : _left!.Contours().Concat(_right!.Contours())).Distinct();

    /// <summary>The depths at which the area changes. <paramref name="whole"/>: the cycle's depth.</summary>
    public IEnumerable<double> Depths(double whole, bool isArea = true)
    {
        if (_curves is not null)
            return _depth > 0 ? [_depth] : isArea ? [whole] : [];
        return _operator switch
        {
            ContourOperator.Without => _left!.Depths(whole, isArea).Concat(_right!.Depths(whole, !isArea)),
            ContourOperator.Either => _left!.Depths(whole).Concat(_right!.Depths(whole)).Concat(_left.Depths(whole, false)).Concat(_right.Depths(whole, false)),
            _ => _left!.Depths(whole, isArea).Concat(_right!.Depths(whole, isArea)),
        };
    }

    /// <summary>True when the point is to be cleared at a depth below the surface.</summary>
    /// <param name="isArea">False for the parts that are taken away.</param>
    public bool IsInside(Point2 p, double depth, double whole, bool isArea = true)
    {
        if (_curves is not null)
            return (isArea ? depth < (_depth > 0 ? _depth : whole) : depth >= _depth) && ContourArea.IsIn(_curves, p);
        return _operator switch
        {
            ContourOperator.Union => _left!.IsInside(p, depth, whole, isArea) || _right!.IsInside(p, depth, whole, isArea),
            ContourOperator.Intersection => _left!.IsInside(p, depth, whole, isArea) && _right!.IsInside(p, depth, whole, isArea),
            ContourOperator.Without => _left!.IsInside(p, depth, whole, isArea) && !_right!.IsInside(p, depth, whole, !isArea),
            _ => (_left!.IsInside(p, depth, whole, isArea) && !_right!.IsInside(p, depth, whole, !isArea))
                || (_right!.IsInside(p, depth, whole, isArea) && !_left.IsInside(p, depth, whole, !isArea)),
        };
    }
}
