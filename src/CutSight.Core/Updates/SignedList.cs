using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CutSight.Core.Updates;

/// <summary>
/// The files of a version with their digests, signed by the build with the key of the project (tools/sign-files.cs). It is a file of
/// the release itself. The digests that GitHub gives come from the same place as the files, so they only show a download that went wrong; the
/// signature shows a file that somebody else has put there. <paramref name="Version"/> is null for a test build.
/// </summary>
public sealed record SignedList(Version? Version, string Commit, DateTimeOffset Made, IReadOnlyList<ReleaseFile> Files)
{
    public const string FileName = "signed-files.txt";
    public const int MaxBytes = 1 << 16;

    private const string Title = "CutSight files 1", Test = "test", SignatureStart = "signature ", TimeForm = "yyyy-MM-ddTHH:mm:ssZ";

    /// <summary>
    /// The public keys that are trusted (ECDSA P-256, SubjectPublicKeyInfo). To change the key, release a version signed with the old one
    /// that has both here; the versions after it can be signed with the new one.
    /// </summary>
    public static IReadOnlyList<string> Keys { get; } =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEi6bh4+jBm9YU1WEcw4DqGA2C5nz40bs9WDb4lPtwszQhDqJuh4/k99XxpOsuiNv83H+bMfyr4uxrS9VTJPDsOQ==",
    ];

    /// <summary>The list as text, with the signature of all that is before it in the last line.</summary>
    public string Sign(ECDsa key)
    {
        var text = new StringBuilder(Title).Append('\n')
            .Append("version ").Append(Version?.ToString(3) ?? Test).Append('\n')
            .Append("commit ").Append(Commit).Append('\n')
            .Append("made ").Append(Made.UtcDateTime.ToString(TimeForm, CultureInfo.InvariantCulture)).Append('\n');
        foreach (var file in Files)
            text.Append(CultureInfo.InvariantCulture, $"file {file.Sha256} {file.Size} {file.Name}\n");
        byte[] signature = key.SignData(Encoding.UTF8.GetBytes(text.ToString()), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return text.Append(SignatureStart).Append(Convert.ToBase64String(signature)).Append('\n').ToString();
    }

    /// <summary>Reads a list. Nothing in it is looked at before the signature is found right.</summary>
    /// <param name="keys">The keys to trust in place of <see cref="Keys"/>, for tests.</param>
    /// <exception cref="UpdateException">None of the keys has signed it.</exception>
    public static SignedList Read(ReadOnlySpan<byte> bytes, IReadOnlyList<string>? keys = null)
    {
        int end = bytes.LastIndexOf(Encoding.ASCII.GetBytes("\n" + SignatureStart)) + 1;
        if (end == 0 || !IsSigned(bytes[..end], Encoding.ASCII.GetString(bytes[(end + SignatureStart.Length)..]).Trim(), keys ?? Keys))
            throw new UpdateException("Its signature is not right, so it may not come from the CutSight project.");

        string[] lines = Encoding.UTF8.GetString(bytes[..end]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        try
        {
            if (lines[0] != Title)
                throw new FormatException();
            string version = Value(lines[1], "version ");
            return new SignedList(version == Test ? null : Version.Parse(version), Value(lines[2], "commit "),
                DateTimeOffset.ParseExact(Value(lines[3], "made "), TimeForm, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                lines.Skip(4).Select(File).ToList());
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException)
        {
            throw new UpdateException("Its list of files has a form that this version of CutSight does not know."); // signed, so from a later CutSight
        }

        static string Value(string line, string start) => line.StartsWith(start, StringComparison.Ordinal) ? line[start.Length..] : throw new FormatException();

        static ReleaseFile File(string line)
        {
            string[] parts = Value(line, "file ").Split(' ', 3);
            return new ReleaseFile(parts[2], "", long.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture), parts[0]);
        }
    }

    /// <summary>
    /// The file of the release as it was signed. An older list, or that of a test build, has a right signature too: so it also has to be of the
    /// version that is offered, and newer than the one that runs.
    /// </summary>
    /// <exception cref="UpdateException">The list is of something else.</exception>
    public ReleaseFile FileFor(Release release, ReleaseFile file, RunningBuild running)
    {
        if (Version != release.Version || !UpdateFeed.IsNewer(Version, Commit, Made, running) || Files.FirstOrDefault(f => f.Name == file.Name) is not { } signed)
            throw new UpdateException("Its signature belongs to another version.");
        return signed with { Url = file.Url };
    }

    private static bool IsSigned(ReadOnlySpan<byte> text, string signature, IReadOnlyList<string> keys)
    {
        var bytes = new byte[256];
        if (!Convert.TryFromBase64String(signature, bytes, out int length))
            return false;
        foreach (string trusted in keys)
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(trusted), out _);
            if (key.VerifyData(text, bytes.AsSpan(0, length), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                return true;
        }
        return false;
    }
}
