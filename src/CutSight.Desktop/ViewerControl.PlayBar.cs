using Avalonia.Layout;
using Avalonia.VisualTree;

namespace CutSight.Desktop;

/// <summary>The bar under the view. In a narrow window what stands beside the time makes room for it: the time can always be dragged.</summary>
public partial class ViewerControl
{
    private const double LeastTimeWidth = 120;
    private const int MostLevels = 6;

    /// <summary>How much of the rest is left out: 0 nothing.</summary>
    private int _playBarLevel;

    private void SetUpPlayBar()
    {
        SimBar.SizeChanged += (_, _) => FitPlayBar();
        SimClock.SizeChanged += (_, _) => FitPlayBar(); // a longer program, or another
        FollowText.SizeChanged += (_, _) => FitPlayBar(); // another language
        FitPlayBar();
    }

    private void FitPlayBar()
    {
        double room = SimBar.Bounds.Width - SimBar.Padding.Left - SimBar.Padding.Right - 12; // 12: beside the time
        if (room <= 0)
            return;
        for (int level = 0; level <= MostLevels; level++)
        {
            LeaveOut(level);
            if (room - WidthOf(PlayButtons) - WidthOf(PlayChoices) - WidthOf(SimClock) >= LeastTimeWidth)
                break;
        }

        static double WidthOf(Control part)
        {
            // What was hidden or shown deep inside does not reach the part by itself before the next layout.
            foreach (var inside in part.GetSelfAndVisualDescendants().OfType<Layoutable>())
                inside.InvalidateMeasure();
            part.Measure(Size.Infinity);
            return part.DesiredSize.Width;
        }
    }

    /// <summary>What goes first has another way: the caption its tip, the start and the end the time bar itself and Home and End, the speed + and −.</summary>
    private void LeaveOut(int level)
    {
        _playBarLevel = level;
        FollowText.IsVisible = level < 1;
        SpeedSlider.Width = level < 2 ? 120 : 60;
        ToStartButton.IsVisible = ToEndButton.IsVisible = level < 3;
        UpdateClock(); // from 4 on only where it is, not how long it all takes
        SpeedSlider.IsVisible = level < 5;
        SpeedIcon.IsVisible = SpeedText.IsVisible = level < 6;
    }
}
