using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using CutSight.Core.Updates;

namespace CutSight.Core.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight-update-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static string Json(string tag, string name, string commit, string made, bool draft = false, bool prerelease = false) => $$"""
        { "tag_name": "{{tag}}", "name": "{{name}}", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
          "created_at": "2020-01-01T00:00:00Z", "target_commitish": "{{commit}}", "body": "notes", "assets": [
          { "name": "CutSight-1-plugin-portable-win-x64.zip", "url": "u/1", "size": 3, "state": "uploaded", "digest": "sha256:aa", "created_at": "{{made}}" },
          { "name": "CutSight-1-portable-win-x64.zip", "url": "u/2", "size": 4, "state": "uploaded", "created_at": "{{made}}" },
          { "name": "CutSight-1-win-x64.zip", "url": "u/3", "size": 5, "state": "uploaded", "digest": "sha256:bb", "created_at": "{{made}}" },
          { "name": "CutSight-1-setup-win-x64.exe", "url": "u/5", "size": 7, "state": "uploaded", "digest": "sha256:cc", "created_at": "{{made}}" },
          { "name": "interface-pictures.zip", "url": "u/4", "size": 6, "state": "uploaded", "created_at": "{{made}}" } ] }
        """;

    private static readonly DateTimeOffset Noon = new(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly string Releases = "[" + string.Join(",",
        Json("test-build", "Test build", "ccc", "2026-05-12T10:00:00Z", draft: true),
        Json("v2.0.0", "CutSight 2.0.0", "ddd", "2026-05-13T10:00:00Z", draft: true),
        Json("v1.9.0", "CutSight 1.9.0", "eee", "2026-05-13T10:00:00Z", prerelease: true),
        Json("v1.10.0", "CutSight 1.10.0", "bbb", "2026-05-11T10:00:00Z"),
        Json("v1.2.0", "CutSight 1.2.0", "aaa", "2026-05-01T10:00:00Z")) + "]";

    [Theory]
    [InlineData("1.2.0", UpdateChannel.Stable, "CutSight 1.10.0")] // not a draft, and 10 is more than 9 and 2
    [InlineData("1.10.0", UpdateChannel.Stable, null)]
    [InlineData("1.11.0", UpdateChannel.Stable, null)]
    [InlineData("1.10.0", UpdateChannel.Test, "Test build")]
    [InlineData("1.2.0", UpdateChannel.Test, "Test build")] // made after the release
    public void The_newest_version_of_the_channel_is_offered(string running, UpdateChannel channel, string? expected)
    {
        var newer = UpdateFeed.Newer(UpdateFeed.Read(Releases), channel, new RunningBuild(Version.Parse(running), "xxx", Noon.AddDays(-20)));
        Assert.Equal(expected, newer?.Name);
    }

    [Fact]
    public void A_test_build_that_is_the_running_one_or_older_is_not_offered()
    {
        var releases = UpdateFeed.Read(Releases);
        Assert.Null(UpdateFeed.Newer(releases, UpdateChannel.Test, new RunningBuild(new Version(1, 10, 0, 0), "ccc", Noon)));
        Assert.Null(UpdateFeed.Newer(releases, UpdateChannel.Test, new RunningBuild(new Version(1, 10, 0, 0), "fff", Noon.AddDays(3))));
        Assert.NotNull(UpdateFeed.Newer(releases, UpdateChannel.Test, new RunningBuild(new Version(1, 10, 0, 0), null, null)));
    }

    [Fact]
    public void The_file_is_the_one_of_the_installation()
    {
        var release = UpdateFeed.Read(Releases)[0];
        Assert.Equal(("u/1", "aa"), (UpdateFeed.PackageFor(release, selfContained: true)!.Url, UpdateFeed.PackageFor(release, selfContained: true)!.Sha256));
        Assert.Equal("u/3", UpdateFeed.PackageFor(release, selfContained: false)!.Url);
        Assert.Equal("u/5", UpdateFeed.SetupOf(release)!.Url);
        Assert.Empty(UpdateFeed.Read("""{ "message": "Not Found" }"""));
    }

    [Fact]
    public void A_file_with_other_bytes_or_without_a_digest_is_not_intact()
    {
        byte[] bytes = [1, 2, 3];
        string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Assert.True(UpdateInstaller.IsIntact(new MemoryStream(bytes), new ReleaseFile("a", "", 3, sha)));
        Assert.False(UpdateInstaller.IsIntact(new MemoryStream([1, 2, 4]), new ReleaseFile("a", "", 3, sha)));
        Assert.False(UpdateInstaller.IsIntact(new MemoryStream(bytes), new ReleaseFile("a", "", 3, null)));
    }

    private string Write(string file, string text)
    {
        string path = Path.Combine(_folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string ReadBack(string file) => File.ReadAllText(Path.Combine(_folder, file));

    private static MemoryStream Package(params (string Name, string Text)[] files)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in files)
                using (var entry = zip.CreateEntry(name).Open())
                    entry.Write(Encoding.UTF8.GetBytes(text));
        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void The_plugin_and_its_viewer_are_replaced_and_the_old_files_go_at_the_next_start()
    {
        Write("CutSight/CutSight.dll", "old plugin");
        Write("CutSight/viewer/CutSight.exe", "old viewer");
        Write("CutSight/viewer/same.dll", "same");
        Write("CutSight/viewer/mine.txt", "kept");
        var installer = new UpdateInstaller(Path.Combine(_folder, "CutSight", "viewer"));
        Assert.True(installer.HasPlugin);
        Assert.False(installer.SelfContained);
        Assert.False(installer.BySetup);

        Assert.True(installer.Install(Package(("README.md", "x"), ("CutSight\\CutSight.dll", "new plugin"), ("CutSight/viewer/CutSight.exe", "new viewer"),
            ("CutSight/viewer/same.dll", "same"), ("CutSight/viewer/sub/added.dll", "added"))));
        Assert.Equal(("new plugin", "new viewer"), (ReadBack("CutSight/CutSight.dll"), ReadBack("CutSight/viewer/CutSight.exe")));
        Assert.Equal(("added", "kept"), (ReadBack("CutSight/viewer/sub/added.dll"), ReadBack("CutSight/viewer/mine.txt")));
        Assert.False(File.Exists(Path.Combine(_folder, "README.md")));
        Assert.Equal("old plugin", ReadBack("CutSight/CutSight.dll.cutsight-old"));

        // Once more before Notepad++ was started again, with the same plugin.
        Assert.False(installer.Install(Package(("CutSight/CutSight.dll", "new plugin"), ("CutSight/viewer/CutSight.exe", "third"))));
        installer.CleanUp();
        Assert.Equal(["CutSight.dll", "CutSight.exe", "added.dll", "mine.txt", "same.dll"],
            Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    /// <summary>A package that does something each time it is read from.</summary>
    private sealed class Watched(byte[] package, Action read) : MemoryStream(package)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            read();
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            read();
            return base.Read(buffer);
        }
    }

    [Fact]
    public async Task A_viewer_that_starts_during_an_update_leaves_its_files_alone()
    {
        Write("tools/CutSight.exe", "old");
        Write("tools/a.dll", "old");
        Write("tools/b.dll", "old");
        Write("tools/left.dll.cutsight-old", "from the update before");
        string folder = Path.Combine(_folder, "tools");
        int met = 0;
        void Start()
        {
            // Another process, so another thread: a thread may take a turn that it already has.
            var other = new Thread(() => new UpdateInstaller(folder).CleanUp());
            other.Start();
            other.Join();
            met += Directory.GetFiles(folder, "*.cutsight-new").Length;
        }
        var package = new Watched(Package(("CutSight/viewer/CutSight.exe", "new"), ("CutSight/viewer/a.dll", "new"), ("CutSight/viewer/b.dll", "new")).ToArray(), Start);
        await Task.Run(() => new UpdateInstaller(folder).Install(package));
        Assert.True(met > 0);
        Assert.Equal(("new", "new", "new"), (ReadBack("tools/CutSight.exe"), ReadBack("tools/a.dll"), ReadBack("tools/b.dll")));

        Assert.Empty(new UpdateInstaller(folder).CleanUp());
        Assert.Equal(3, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public void The_libraries_of_the_window_before_go_unless_the_viewer_still_names_them()
    {
        foreach (string file in new[] { "PresentationFramework.dll", "GLWpfControl.dll", "System.Xaml.dll", "WindowsBase.dll", "OpenTK.Graphics.dll", "mine.txt" })
            Write("tools/" + file, "x");
        var installer = new UpdateInstaller(Path.Combine(_folder, "tools"));
        installer.RemoveOldWindow();
        Assert.Equal(6, Directory.GetFiles(Path.Combine(_folder, "tools")).Length); // without the list of what is its own nothing is touched

        Write("tools/CutSight.deps.json", """{"runtime":{"lib/System.Xaml.dll":{},"OpenTK.Graphics.dll":{}}}""");
        installer.RemoveOldWindow();
        Assert.Equal(["CutSight.deps.json", "OpenTK.Graphics.dll", "System.Xaml.dll", "WindowsBase.dll", "mine.txt"],
            Directory.GetFiles(Path.Combine(_folder, "tools")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_viewer_on_its_own_leaves_the_plugin_out()
    {
        Write("tools/CutSight.exe", "old");
        Write("tools/coreclr.dll", "runtime");
        var installer = new UpdateInstaller(Path.Combine(_folder, "tools"));
        Assert.False(installer.HasPlugin);
        Assert.True(installer.SelfContained);
        Assert.False(installer.Install(Package(("CutSight/CutSight.dll", "plugin"), ("CutSight/viewer/CutSight.exe", "new"))));
        Assert.Equal("new", ReadBack("tools/CutSight.exe"));
        Assert.False(File.Exists(Path.Combine(_folder, "tools", "CutSight.dll")));
    }

    [Theory]
    [InlineData("CutSight/CutSight.dll")] // in Notepad++
    [InlineData("CutSight/LICENSE")] // only the viewer
    public void What_the_installer_has_put_there_is_known(string other)
    {
        Write(other, "x");
        Write("CutSight/unins000.exe", "x");
        Write("CutSight/viewer/CutSight.exe", "x");
        Assert.True(new UpdateInstaller(Path.Combine(_folder, "CutSight", "viewer")).BySetup);
    }

    [Theory]
    [InlineData("CutSight/viewer/../../../out.txt")]
    [InlineData("CutSight/viewer/sub")] // a folder of that name is in the way
    public void A_package_that_cannot_be_put_in_place_changes_nothing(string bad)
    {
        Write("CutSight/CutSight.dll", "old plugin");
        Write("CutSight/viewer/CutSight.exe", "old viewer");
        Write("CutSight/viewer/sub/file.txt", "kept");
        var installer = new UpdateInstaller(Path.Combine(_folder, "CutSight", "viewer"));
        Assert.ThrowsAny<Exception>(() => installer.Install(Package(("CutSight/CutSight.dll", "new"), ("CutSight/viewer/CutSight.exe", "new"),
            ("CutSight/viewer/added.dll", "new"), (bad, "bad"))));
        Assert.Equal(("old plugin", "old viewer"), (ReadBack("CutSight/CutSight.dll"), ReadBack("CutSight/viewer/CutSight.exe")));
        Assert.Equal(3, Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void Another_program_is_not_installed()
    {
        Write("CutSight/viewer/CutSight.exe", "old viewer");
        var installer = new UpdateInstaller(Path.Combine(_folder, "CutSight", "viewer"));
        Assert.Throws<UpdateException>(() => installer.Install(Package(("Other/viewer/CutSight.exe", "new"))));
        Assert.Equal("old viewer", ReadBack("CutSight/viewer/CutSight.exe"));
    }

    /// <summary>Answers in place of GitHub.</summary>
    private sealed class Answers(Func<HttpRequestMessage, HttpContent?> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(answer(request) is { } content ? new HttpResponseMessage { Content = content } : new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task The_client_asks_with_the_name_of_the_program_only()
    {
        HttpRequestMessage? asked = null;
        var client = new UpdateClient(new HttpClient(new Answers(r => { asked = r; return new StringContent(Releases); })));
        var found = await client.FindAsync(UpdateChannel.Stable, new RunningBuild(new Version(1, 2, 0), null, null));
        Assert.Equal("CutSight 1.10.0", found?.Name);
        Assert.Equal("CutSight", asked!.Headers.UserAgent.ToString());
        Assert.Null(asked.Headers.Authorization);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            new UpdateClient(new HttpClient(new Answers(_ => null))).FindAsync(UpdateChannel.Stable, new RunningBuild(new Version(1, 2, 0), null, null)));
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3 }, true)]
    [InlineData(new byte[] { 1, 2, 4 }, false)]
    [InlineData(new byte[] { 1, 2 }, false)]
    [InlineData(new byte[] { 1, 2, 3, 4 }, false)]
    public async Task A_download_is_checked(byte[] sent, bool good)
    {
        var client = new UpdateClient(new HttpClient(new Answers(_ => new ByteArrayContent(sent))));
        var file = new ReleaseFile("a", "https://example.com/a", 3, Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })));
        var into = new MemoryStream();
        if (!good)
        {
            await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(file, into));
            return;
        }
        await client.DownloadAsync(file, into);
        Assert.Equal((0L, 3), (into.Position, into.ToArray().Length));
    }
}
