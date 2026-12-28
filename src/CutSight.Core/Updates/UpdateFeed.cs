using System.Text.Json;

namespace CutSight.Core.Updates;

/// <summary>Which versions are offered: released ones, or also the builds that are still being tried.</summary>
public enum UpdateChannel
{
    Stable,
    Test,
}

/// <summary>The build that runs. <paramref name="Commit"/> and <paramref name="Made"/> are null for one made by hand.</summary>
public sealed record RunningBuild(Version Version, string? Commit, DateTimeOffset? Made);

/// <summary>A file of a release. <paramref name="Url"/> is its address in the interface of GitHub, which takes a key.</summary>
public sealed record ReleaseFile(string Name, string Url, long Size, string? Sha256);

/// <summary>A version that can be downloaded. <paramref name="Version"/> is null for a test build, known by its commit.</summary>
public sealed record Release(string Name, Version? Version, string Commit, DateTimeOffset Made, string Notes, IReadOnlyList<ReleaseFile> Files)
{
    public bool IsTest => Version is null;
}

/// <summary>Reads the list of releases of a GitHub repository and finds the one to offer.</summary>
public static class UpdateFeed
{
    /// <summary>The name that the build gives to the release of a branch that is being tried.</summary>
    public const string TestName = "Test build";

    /// <summary>The releases in the answer of <c>/repos/…/releases</c>; those of another form are left out.</summary>
    public static IReadOnlyList<Release> Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return [];
        var releases = new List<Release>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            string name = Text(item, "name"), tag = Text(item, "tag_name");
            bool test = name == TestName;
            Version? version = null;
            if (!test && (Flag(item, "draft") || Flag(item, "prerelease") || !TryVersion(tag, out version)))
                continue;
            if (!item.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                continue;

            var files = new List<ReleaseFile>();
            // The time of the files, not of the release: GitHub gives the release that of its commit.
            var made = DateTimeOffset.MinValue;
            foreach (var asset in assets.EnumerateArray())
            {
                if (Text(asset, "state") is not ("uploaded" or ""))
                    continue;
                string digest = Text(asset, "digest");
                files.Add(new ReleaseFile(Text(asset, "name"), Text(asset, "url"),
                    asset.TryGetProperty("size", out var size) && size.TryGetInt64(out long bytes) ? bytes : 0,
                    digest.StartsWith("sha256:", StringComparison.Ordinal) ? digest["sha256:".Length..] : null));
                if (asset.TryGetProperty("created_at", out var created) && created.TryGetDateTimeOffset(out var time) && time > made)
                    made = time;
            }
            if (files.Count > 0)
                releases.Add(new Release(name, version, Text(item, "target_commitish"), made, Text(item, "body"), files));
        }
        return releases;
    }

    /// <summary>The release to offer in place of the running build, or null when there is nothing newer.</summary>
    public static Release? Newer(IEnumerable<Release> releases, UpdateChannel channel, RunningBuild running)
    {
        return releases.Where(r => (channel == UpdateChannel.Test || !r.IsTest) && IsNewer(r.Version, r.Commit, r.Made, running))
            .OrderByDescending(r => r.Made).FirstOrDefault();
    }

    /// <summary>Whether a version, or a test build when <paramref name="version"/> is null, comes after the running one.</summary>
    internal static bool IsNewer(Version? version, string commit, DateTimeOffset made, RunningBuild running) => version is not null
        ? version > Three(running.Version)
        : commit != running.Commit && (running.Made is not { } since || made > since); // one left from before the running one is not an update

    /// <summary>
    /// The file of a release for an installation: with the .NET runtime inside or without it. The one with Notepad++
    /// inside is never taken; an update leaves the editor alone.
    /// </summary>
    public static ReleaseFile? PackageFor(Release release, bool selfContained) => release.Files.FirstOrDefault(f =>
        f.Name.EndsWith(selfContained ? "-plugin-portable-win-x64.zip" : "-win-x64.zip", StringComparison.OrdinalIgnoreCase) &&
        (selfContained || !f.Name.Contains("portable", StringComparison.OrdinalIgnoreCase)));

    /// <summary>The installer of a release, which is also the update of what an installer has put there.</summary>
    public static ReleaseFile? SetupOf(Release release) =>
        release.Files.FirstOrDefault(f => f.Name.EndsWith("-setup-win-x64.exe", StringComparison.OrdinalIgnoreCase));

    /// <summary>The AppImage of a release, for Linux.</summary>
    public static ReleaseFile? AppImageOf(Release release) =>
        release.Files.FirstOrDefault(f => f.Name.EndsWith("-linux-x64.AppImage", StringComparison.OrdinalIgnoreCase));

    private static bool TryVersion(string tag, out Version? version)
    {
        version = null;
        if (!tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var read))
            return false;
        version = Three(read);
        return true;
    }

    private static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    private static bool Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
