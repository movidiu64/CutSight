using CutSight.Core.Geometry;

namespace CutSight.Core.Tests;

public class FreeAreaTests
{
    private static readonly ViewArea View = new(0, 0, 800, 600);

    [Fact]
    public void All_of_the_view_is_free_when_nothing_lies_over_it() => Assert.Equal(View, View.LargestFor(3, 1, []));

    [Theory]
    [InlineData(4, 1, 0, 300, 500, 600)]  // a long part goes under the list
    [InlineData(1, 5, 300, 0, 500, 600)]  // a high one between the two
    public void The_place_is_the_one_where_the_part_is_seen_largest(double width, double height, double left, double top, double right, double bottom)
    {
        ViewArea list = new(0, 0, 300, 300), panel = new(500, 0, 800, 600);
        Assert.Equal(new ViewArea(left, top, right, bottom), View.LargestFor(width, height, [list, panel]));
    }

    [Fact]
    public void What_reaches_past_the_view_counts_only_inside_it() =>
        Assert.Equal(new ViewArea(0, 100, 800, 600), View.LargestFor(1, 1, [new(-400, -20, 900, 100)]));

    [Fact]
    public void A_view_that_is_covered_whole_is_taken_as_it_is() => Assert.Equal(View, View.LargestFor(1, 1, [new(-1, -1, 801, 601)]));

    [Fact]
    public void The_place_never_meets_what_lies_over_the_view()
    {
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            var covered = Enumerable.Range(0, 4).Select(_ =>
            {
                double x = random.Next(-100, 700), y = random.Next(-100, 500);
                return new ViewArea(x, y, x + random.Next(20, 400), y + random.Next(20, 300));
            }).ToList();
            var place = View.LargestFor(random.Next(1, 100), random.Next(1, 100), covered);
            if (place == View)
                continue;
            Assert.True(place is { Left: >= 0, Top: >= 0, Right: <= 800, Bottom: <= 600, Width: > 0, Height: > 0 });
            Assert.DoesNotContain(covered, c => c.Left < place.Right && place.Left < c.Right && c.Top < place.Bottom && place.Top < c.Bottom);
        }
    }
}
