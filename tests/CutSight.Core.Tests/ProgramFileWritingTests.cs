using System.Text;
using CutSight.Core.Editing;

namespace CutSight.Core.Tests;

/// <summary>Programs written to the disk, and the files beside them that are read with them.</summary>
public sealed class ProgramFileWritingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string name, string text, Encoding? encoding = null)
    {
        string file = Path.Combine(_folder, name);
        File.WriteAllBytes(file, (encoding ?? new UTF8Encoding(false)).GetBytes(text));
        return file;
    }

    [Fact]
    public void File_that_cannot_be_written_to_its_end_stays_as_it_was()
    {
        string file = Write("a.nc", "G0 X1.\nM30\n");
        Assert.Throws<IOException>(() => ProgramFile.WriteWhole(file, to =>
        {
            to.Write("G0 X2"u8);
            throw new IOException("the disk is full");
        }));
        Assert.Equal("G0 X1.\nM30\n", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(_folder));
    }

    [Fact]
    public void File_is_replaced_or_made_whole_and_nothing_is_left_beside_it()
    {
        string file = Path.Combine(_folder, "a.nc");
        ProgramFile.WriteWhole(file, "G0 X1. Y1.\n"u8.ToArray());
        ProgramFile.WriteWhole(file, "G0 X2.\n"u8.ToArray());
        Assert.Equal("G0 X2.\n", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFiles(_folder));
    }

    [Fact]
    public void File_keeps_its_rights_and_a_link_stays_a_link()
    {
        if (OperatingSystem.IsWindows())
            return; // File.Replace keeps them there, and links ask for the administrator
        string file = Write("a.nc", "G0 X1.\n"), link = Path.Combine(_folder, "link.nc");
        const UnixFileMode rights = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.GroupWrite;
        File.SetUnixFileMode(file, rights);
        File.CreateSymbolicLink(link, "a.nc");
        ProgramFile.WriteWhole(link, "G0 X2.\n"u8.ToArray());
        Assert.Equal("G0 X2.\n", File.ReadAllText(file));
        Assert.Equal(rights, File.GetUnixFileMode(file));
        Assert.Equal("a.nc", new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void File_that_another_program_holds_is_not_replaced()
    {
        string file = Write("a.nc", "G0 X1.\n");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => ProgramFile.WriteWhole(file, "G0 X2.\n"u8.ToArray()));
        Assert.Equal("G0 X1.\n", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("latin1")]
    public void Subprogram_file_is_read_in_its_own_encoding(string encoding)
    {
        string main = Write("main.nc", "M98 P2001\n");
        Write("O2001.nc", "O2001\nT2 M6 (FREZA Ø16)\nM99\n", Encoding.GetEncoding(encoding));
        Assert.Equal(("O2001\nT2 M6 (FREZA Ø16)\nM99\n", "O2001.nc"), ProgramFolder.Subprogram(main, 2001));
    }

    [Fact]
    public void Subprogram_files_that_are_others_now_are_found()
    {
        string main = Write("main.nc", "M98 P2001\n"), first = Write("O2001.nc", "M99\n");
        var files = new SubprogramFiles(main);
        Assert.Equal("M99\n", files.Subprogram(2001)!.Value.Text);
        Assert.Null(files.Subprogram(2002));
        Assert.Null(files.Named("SLOT"));
        Assert.Null(files.Changed());

        string second = Write("O2002.nc", "M99\n");
        Assert.Equal("O2002.nc", files.Changed());
        File.Delete(second);
        Assert.Null(files.Changed());

        Write("O2001.nc", "G1 X1.\nM99\n");
        Assert.Equal("O2001.nc", files.Changed());
        Assert.NotNull(files.Subprogram(2001));
        Assert.Null(files.Changed());
        File.Delete(first);
        Assert.Equal("O2001.nc", files.Changed());
    }
}
