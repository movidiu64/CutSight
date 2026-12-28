using System.Net.Http.Headers;

namespace CutSight.Core.Updates;

/// <summary>Asks GitHub for the versions of CutSight and downloads one. Sends nothing about the user or the programs.</summary>
/// <param name="keys">The keys to trust in place of <see cref="SignedList.Keys"/>, for tests.</param>
public sealed class UpdateClient(HttpClient http, IReadOnlyList<string>? keys = null)
{
    public const string Page = "https://github.com/movidiu64/CutSight/releases";
    private const string Feed = "https://api.github.com/repos/movidiu64/CutSight/releases?per_page=20";

    /// <summary>The version to offer in place of the running one, or null when there is nothing newer.</summary>
    /// <exception cref="HttpRequestException">GitHub could not be reached or refused.</exception>
    public async Task<Release?> FindAsync(UpdateChannel channel, RunningBuild running, CancellationToken cancel = default)
    {
        using var response = await GetAsync(Feed, "application/vnd.github+json", cancel);
        return UpdateFeed.Newer(UpdateFeed.Read(await response.Content.ReadAsStringAsync(cancel)), channel, running);
    }

    /// <summary>Downloads a file of a release and checks it against the list that the project has signed. Without a right signature it is not even asked for.</summary>
    /// <param name="progress">Told how much is here, 0 to 1.</param>
    /// <returns>The file with the size and digest that were signed.</returns>
    /// <exception cref="UpdateException">The release is not signed, or what came is not its file.</exception>
    public async Task<ReleaseFile> DownloadAsync(Release release, ReleaseFile file, RunningBuild running, Stream into, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (release.Files.FirstOrDefault(f => f.Name == SignedList.FileName) is not { } list)
            throw new UpdateException("It is not signed, so it may not come from the CutSight project.");
        var signed = new MemoryStream();
        await CopyAsync(list with { Size = SignedList.MaxBytes }, signed, null, cancel);
        file = SignedList.Read(signed.ToArray(), keys).FileFor(release, file, running);

        long done = await CopyAsync(file, into, progress, cancel);
        into.Position = 0;
        if (done != file.Size || !UpdateInstaller.IsIntact(into, file))
            throw new UpdateException("The downloaded file is not the one of the release.");
        into.Position = 0;
        return file;
    }

    /// <summary>Copies a file, and stops when it is longer than its size says.</summary>
    /// <returns>How many bytes came.</returns>
    private async Task<long> CopyAsync(ReleaseFile file, Stream into, IProgress<double>? progress, CancellationToken cancel)
    {
        using var response = await GetAsync(file.Url, "application/octet-stream", cancel);
        await using var from = await response.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[1 << 16];
        long done = 0;
        for (int read; (read = await from.ReadAsync(buffer, cancel)) > 0;)
        {
            done += read;
            if (done > file.Size)
                break;
            await into.WriteAsync(buffer.AsMemory(0, read), cancel);
            progress?.Report((double)done / file.Size);
        }
        return done;
    }

    private async Task<HttpResponseMessage> GetAsync(string address, string accept, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("CutSight", null)); // GitHub wants a name
        request.Headers.Accept.ParseAdd(accept);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        try
        {
            return response.EnsureSuccessStatusCode();
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}
