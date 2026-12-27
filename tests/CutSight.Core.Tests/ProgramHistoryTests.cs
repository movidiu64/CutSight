using CutSight.Core.Editing;

namespace CutSight.Core.Tests;

public class ProgramHistoryTests
{
    [Fact]
    public void The_newest_program_comes_first_and_only_once()
    {
        var history = new ProgramHistory().With("/a.nc").With("/b.nc").With("/a.nc");
        Assert.Equal(["/a.nc", "/b.nc"], history.Recent);
        Assert.Equal(["/b.nc"], history.Without("/a.nc").Recent);
    }

    [Fact]
    public void Open_programs_are_not_offered_and_the_list_has_an_end()
    {
        var history = Enumerable.Range(0, 50).Aggregate(new ProgramHistory(), (h, i) => h.With($"/{i}.nc"));
        Assert.Equal(ProgramHistory.Most, history.Recent.Count);
        var offered = history.Offered(["/49.nc", "/47.nc"]);
        Assert.Equal(ProgramHistory.Shown, offered.Count);
        Assert.Equal(["/48.nc", "/46.nc"], offered.Take(2));
    }

    [Theory]
    [InlineData("/parts/O1.nc", 44, "/parts")]
    [InlineData("/home/shop/programs/customers/2026/plates/large/second side/O1.nc", 44, "/home/…/2026/plates/large/second side")]
    [InlineData("/a_folder_with_a_name_that_is_longer_than_what_fits/O1.nc", 20, "…nger_than_what_fits")]
    public void A_long_folder_keeps_its_start_and_its_end(string path, int most, string expected)
    {
        string folder = ProgramHistory.ShortFolder(path, most).Replace('\\', '/');
        Assert.Equal(expected, folder);
        Assert.True(folder.Length <= most);
    }
}
