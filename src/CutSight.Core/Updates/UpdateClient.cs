using System.Net.Http.Headers;

namespace CutSight.Core.Updates;

/// <summary>Asks GitHub for the versions of CutSight and downloads one. Sends nothing about the user or the programs.</summary>
public sealed class UpdateClient(HttpClient http)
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

    /// <summary>Downloads a file and checks it against the size and digest of the release.</summary>
    /// <param name="progress">Told how much is here, 0 to 1.</param>
    /// <exception cref="UpdateException">What came is not the file of the release.</exception>
    public async Task DownloadAsync(ReleaseFile file, Stream into, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var response = await GetAsync(file.Url, "application/octet-stream", cancel);
        await using var from = await response.Content.ReadAsStreamAsync(cancel);
        var buffer = new byte[1 << 16];
        long done = 0;
        for (int read; (read = await from.ReadAsync(buffer, cancel)) > 0;)
        {
            done += read;
            if (done > file.Size)
                break; // longer than the release says: not downloaded to its end
            await into.WriteAsync(buffer.AsMemory(0, read), cancel);
            progress?.Report((double)done / file.Size);
        }
        into.Position = 0;
        if (done != file.Size || !UpdateInstaller.IsIntact(into, file))
            throw new UpdateException("The downloaded file is not the one of the release.");
        into.Position = 0;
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
