using CutSight.Desktop.Rendering;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>Where the tool hits the stock or the fixture, marked on the path, on the tool while it is there, and on the time bar.</summary>
public partial class ViewerControl
{
    private static readonly IBrush HitBrush = new LegendEntry(ToolpathRenderer.HitColour, "").Brush;
    private static readonly IBrush MayHitBrush = new LegendEntry(ToolpathRenderer.MayHitColour, "").Brush;

    private IReadOnlyList<Contact> _stockContacts = [];
    private IReadOnlyList<Contact> _fixtureContacts = [];

    private void ShowContacts()
    {
        // As in the messages: red for an error, amber for a warning.
        var contacts = _stockContacts.Select(c => (Contact: c, Sure: !c.IfEachAxis && !ToolDefinition.IsAssumed(_toolpath.Tools.GetValueOrDefault(_toolpath.Moves[c.MoveIndex].Tool), c.Part)))
            .Concat(_fixtureContacts.Select(c => (Contact: c, Sure: !c.IfEachAxis && !c.IfProbeGoesOn && !((_toolpath.IsTurning || c.Part == ToolPart.Spindle) && ToolDefinition.IsAssumed(_toolpath.Tools.GetValueOrDefault(_toolpath.Moves[c.MoveIndex].Tool), c.Part))))).ToList();
        _renderer.SetContacts(_toolpath, contacts);
        LegendList.ItemsSource = _renderer.Legend;

        // The sure ones last, over the others; those that follow each other are one mark.
        var marks = new List<((double Start, double End) Time, IBrush Brush)>();
        foreach (var (contact, sure) in contacts.OrderBy(c => c.Sure).ThenBy(c => c.Contact.MoveIndex).ThenBy(c => c.Contact.From))
        {
            double start = _timeline.StartOf(contact.MoveIndex), length = _timeline.StartOf(contact.MoveIndex + 1) - start;
            var (from, to, brush) = (start + contact.From * length, start + contact.To * length, sure ? HitBrush : MayHitBrush);
            if (marks.Count > 0 && marks[^1].Brush == brush && from <= marks[^1].Time.End + _timeline.TotalSeconds / 2000)
                marks[^1] = ((marks[^1].Time.Start, Math.Max(marks[^1].Time.End, to)), brush);
            else
                marks.Add(((from, to), brush));
        }
        TimeStrip.Mark(marks);

        if (_simActive && _timeline.MoveCount > 0)
            _renderer.SetSimulation(_toolpath, _timeline.Locate(_simTime));
        View.Draw();
    }
}
