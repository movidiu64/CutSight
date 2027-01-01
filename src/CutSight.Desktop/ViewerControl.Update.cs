using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using CutSight.Core.Updates;

namespace CutSight.Desktop;

/// <summary>Updates, on their page of the settings: looks for a newer version, puts it in place and starts it.</summary>
public partial class ViewerControl
{
    internal const string Updated = "--updated", UpdatedPlugin = "--updated-plugin";

    private static readonly RunningBuild Running = ReadRunning();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>Installed on Linux from the package: only the package manager replaces it, with the rights of the administrator.</summary>
    private static readonly bool ByPackage = OperatingSystem.IsLinux() && AppContext.BaseDirectory.TrimEnd('/') == "/usr/lib/cutsight";

    /// <summary>It is from a release, and not built from the source on Linux.</summary>
    private static readonly bool InReleases = OperatingSystem.IsWindows() || AppImage.Running is not null || ByPackage;

    private readonly UpdateClient _updates = new(Http);
    private Release? _update;
    private LocalText? _updateText;
    private CancellationTokenSource? _updateCancel;
    private bool _updateFailed;
    private bool? _inPlace; // the files of the new version are there and this one still runs; true: with another plugin
    private Task<bool>? _installing; // files being exchanged: not to be stopped half way

    private static RunningBuild ReadRunning()
    {
        var assembly = Assembly.GetExecutingAssembly();
        // "0.3.0+commit", written by the build when it knows the commit.
        string? commit = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+').ElementAtOrDefault(1);
        string? made = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Made")?.Value;
        return new RunningBuild(assembly.GetName().Version ?? new Version(0, 0, 0), commit,
            DateTimeOffset.TryParse(made, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null);
    }

    /// <summary>The version and how it was started, for the log.</summary>
    internal static string Describe() =>
        $"CutSight {Running.Version.ToString(3)}, commit {Running.Commit ?? "unknown"}, made {Running.Made?.ToString("u", CultureInfo.InvariantCulture) ?? "unknown"}"
        + $"{(Program.Updated is null ? "" : ", just updated")}{(Program.Dock != 0 ? ", in Notepad++" : "")}{(Program.File is null ? "" : ", with a program")}; {Log.System}";

    private async void LookForUpdateAtStart()
    {
        if (OperatingSystem.IsWindows())
        {
            var installer = new UpdateInstaller(AppContext.BaseDirectory);
            // The files of the version before, which may still be ending.
            await Task.Run(installer.RemoveOldWindow);
            for (int i = 0; i < 5 && (await Task.Run(installer.CleanUp)).Count > 0; i++)
                await Task.Delay(TimeSpan.FromSeconds(2));
        }
        if (!InReleases || !_settings.FindUpdates || DateTimeOffset.Now - _settings.UpdatesAsked < TimeSpan.FromDays(1))
            return;
        await FindUpdate(quiet: true);
    }

    /// <param name="quiet">Not asked for by the user: without a network nothing is said.</param>
    private async Task FindUpdate(bool quiet)
    {
        if (_updateCancel is not null || _inPlace is not null)
            return;
        if (!HasOpenSsl())
        {
            if (!quiet)
                Fail("CutSight needs OpenSSL (libssl) to ask GitHub, and this system does not have it.");
            ShowUpdate();
            return;
        }
        using var cancel = _updateCancel = new CancellationTokenSource();
        var channel = _settings.UpdateChannel;
        if (!quiet)
            Say("Looking for a newer version…");
        try
        {
            _update = await _updates.FindAsync(channel, Running, cancel.Token);
            _settings.UpdatesAsked = DateTimeOffset.Now;
            SaveSettings();
            if (_update is not null)
                _updateText = Describe(_update);
            else if (!quiet)
                _updateText = "This is the newest version.";
            _updateFailed = false;
            Log.Write($"Looked for a newer version: {(_update is null ? "none" : $"one made {_update.Made:u}")}");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _updateText = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!quiet)
                Fail($"The list of versions could not be read from GitHub. {ex.Reason()}");
        }
        finally
        {
            _updateCancel = null;
        }
        ShowUpdate();

        static LocalText Describe(Release release)
        {
            if (release.Version is { } version && !release.IsTest)
                return $"There is a newer version, {version.ToString(3)}.";
            return $"There is a newer test build, from {release.Made.LocalDateTime:g}.";
        }
    }

    /// <summary>On Linux .NET ends the whole program at the first secure connection when there is no OpenSSL.</summary>
    private static bool HasOpenSsl()
    {
        if (!OperatingSystem.IsLinux())
            return true;
        foreach (string name in new[] { "libssl.so.3", "libssl.so.1.1" })
        {
            if (NativeLibrary.TryLoad(name, out nint library))
            {
                NativeLibrary.Free(library);
                return true;
            }
        }
        return false;
    }

    private async void Update_Click(object? sender, RoutedEventArgs e)
    {
        if (_updateCancel is { } running)
        {
            running.Cancel();
            return;
        }
        if (_inPlace is not null)
        {
            await RestartWhenSaved();
            return;
        }
        if (!InReleases)
        {
            _updateText = "This CutSight was built from its source, and does not update itself. The list of versions has the packages.";
            ShowUpdate();
            return;
        }
        if (_update is null)
        {
            await FindUpdate(quiet: false);
            return;
        }
        if (ByPackage)
        {
            Browse(UpdateClient.Page);
            return;
        }
        if (await MayLeaveText()) // the viewer starts again
            await InstallUpdate(_update);
    }

    private async Task InstallUpdate(Release release)
    {
        var installer = new UpdateInstaller(AppContext.BaseDirectory);
        string? image = AppImage.Running;
        if ((image is not null ? UpdateFeed.AppImageOf(release) : installer.BySetup ? UpdateFeed.SetupOf(release) : UpdateFeed.PackageFor(release, installer.SelfContained)) is not { } file)
        {
            Fail("This version has no file for this installation.");
            ShowUpdate();
            return;
        }
        using var cancel = _updateCancel = new CancellationTokenSource();
        Log.Write($"Update to the version made {release.Made:u}{(installer.BySetup ? ", with the installer" : "")}");
        string package = Path.Combine(Path.GetTempPath(), $"CutSight-{Guid.NewGuid():N}{(installer.BySetup ? ".exe" : ".zip")}");
        try
        {
            Say($"Downloading {file.Size / 1048576.0:0} MB…");
            SettingsCard.UpdateProgress.Value = 0;
            var keep = installer.BySetup ? FileOptions.Asynchronous : FileOptions.DeleteOnClose | FileOptions.Asynchronous;
            await using (var download = new FileStream(package, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, keep))
            {
                file = await _updates.DownloadAsync(release, file, Running, download, new Progress<double>(done => SettingsCard.UpdateProgress.Value = done), cancel.Token);
                if (!installer.BySetup)
                {
                    _installing = Task.Run(() =>
                    {
                        if (image is null)
                            return installer.Install(download);
                        AppImage.Replace(download, image);
                        return false;
                    }, CancellationToken.None);
                    Say("Putting the new version in place…");
                    await _installing;
                }
            }
            if (installer.BySetup)
            {
                _installing = RunSetup(package, file);
                Say("Putting the new version in place. Windows asks for your permission first.");
            }
            _inPlace = await _installing!;
            await RestartWhenSaved();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _updateText = "Not updated.";
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == Declined)
        {
            _updateText = "Not updated.";
        }
        catch (UnauthorizedAccessException)
        {
            Fail(image is not null
                ? "The folder of CutSight cannot be written. Move the AppImage into a folder of yours, start it there and try again."
                : "The folder of CutSight cannot be written without administrator rights. Download the installer from the page of the versions: it replaces this one, and later updates ask for the rights themselves.");
        }
        catch (Exception ex) when (ex is UpdateException or HttpRequestException or IOException or OperationCanceledException or InvalidDataException
            or System.ComponentModel.Win32Exception)
        {
            Log.Error("in the update", ex);
            Fail($"Not updated; this version stays. {ex.Reason()}");
        }
        finally
        {
            if (installer.BySetup)
                DeleteQuietly(package);
            _updateCancel = null;
            _installing = null;
        }
        ShowUpdate();
    }

    private const int Declined = 1223; // ERROR_CANCELLED: No to the question of Windows

    /// <summary>Lets the installer of the new version replace the files of this one, which goes on meanwhile.</summary>
    /// <param name="file">As it was signed.</param>
    /// <returns>Whether the plugin changed too.</returns>
    private static async Task<bool> RunSetup(string path, ReleaseFile file)
    {
        // Open until the end, so that no other program can put its own file there before it runs as administrator.
        await using var setup = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!await Task.Run(() => UpdateInstaller.IsIntact(setup, file)))
            throw new UpdateException("The downloaded file is not the one of the release.");
        var start = new ProcessStartInfo(path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE=1") { UseShellExecute = true };
        using var process = await Task.Run(() => Process.Start(start)) ?? throw new UpdateException("The installer did not start.");
        await process.WaitForExitAsync();
        return process.ExitCode switch
        {
            0 => false,
            SetupChangedPlugin => true,
            int code => throw new UpdateException($"The installer ended with code {code}."),
        };
    }

    private const int SetupChangedPlugin = 100; // ExitPluginChanged in Setup.pas

    private static void DeleteQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal bool IsInstalling => _installing is { IsCompleted: false };

    /// <summary>The viewer closes: a download is given up, an exchange of files is finished first.</summary>
    private async Task EndUpdate()
    {
        if (_installing is null)
        {
            _updateCancel?.Cancel();
            return;
        }
        await Task.WhenAny(_installing);
    }

    /// <summary>
    /// The text could be changed all the time while the new version came: it is asked for again. With Cancel this version goes on, and the
    /// new one starts the next time.
    /// </summary>
    internal async Task RestartWhenSaved()
    {
        if (await MayLeaveText())
        {
            await Restart(_inPlace == true);
            return;
        }
        Say("The new version is in place. It starts with the next start of CutSight.");
    }

    /// <summary>Starts the new version where this one is, with the same program, and ends this one.</summary>
    private async Task Restart(bool plugin)
    {
        var start = new ProcessStartInfo(Program.Own) { UseShellExecute = false };
        if (Program.Dock != 0)
        {
            start.ArgumentList.Add("--dock");
            start.ArgumentList.Add(Program.Dock.ToString(CultureInfo.InvariantCulture));
        }
        else if (_bridge is not null)
        {
            start.ArgumentList.Add(Program.LinkedArgument);
        }
        start.ArgumentList.Add(plugin ? UpdatedPlugin : Updated);
        if (!NotepadConnected && _path is not null && File.Exists(_path)) // Notepad++ sends its program by itself
            start.ArgumentList.Add(_path);
        await DisposeAsync(); // the settings are saved and the link with Notepad++ is free before the new viewer starts
        try
        {
            using var next = Process.Start(start);
            Log.Write($"The new version is started: [{next?.Id}]");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log.Error("at the start of the new version", ex);
            Fail($"The new version is in place, but it did not start. {ex.Reason()}");
            (_update, _inPlace) = (null, null);
            ShowUpdate();
            return;
        }
        EndForSure();
        App.Shutdown(0);
    }

    /// <summary>Two viewers would share the graphics card, and the older one has no window any more: whatever holds it up, it ends.</summary>
    private static void EndForSure() => new Thread(() =>
    {
        Thread.Sleep(TimeSpan.FromSeconds(10));
        Log.End("Did not end by itself after the update: ended now");
        Environment.Exit(0);
    }) { IsBackground = true }.Start();

    /// <summary>The first start after an update.</summary>
    internal void ShowUpdated(bool plugin)
    {
        _updateText = plugin
            ? (LocalText)$"CutSight is now version {Running.Version.ToString(3)}. Start Notepad++ again when you can, for its new plugin."
            : $"CutSight is now version {Running.Version.ToString(3)}.";
        ShowUpdate();
        Loaded += (_, _) => Dispatcher.UIThread.Post(() => OpenSettings(SettingsPage.Updates), DispatcherPriority.ApplicationIdle);
    }

    private void Say(LocalText text)
    {
        _updateText = text;
        _updateFailed = false;
        ShowUpdate();
    }

    private void Fail(LocalText text)
    {
        _updateText = text;
        _updateFailed = true;
    }

    private void ShowUpdate()
    {
        bool busy = _updateCancel is not null;
        var card = SettingsCard;
        card.UpdateText.Text = _updateText?.Local ?? "";
        card.UpdateText.Foreground = _updateFailed ? PageParts.Brush(PageParts.Red) : Foreground;
        card.UpdateText.IsVisible = _updateText is not null;
        card.UpdateProgress.IsVisible = busy && _update is not null && _inPlace is null;
        card.UpdateButton.IsEnabled = _installing is null;
        card.UpdateButton.Content = busy ? T("Cancel") : _inPlace is not null ? T("Restart now") : _update is not null ? ByPackage ? T("Download the package…") : T("Update and restart") : T("Look now");
        UpdateDot.IsVisible = _update is not null;
    }

    private void ChooseChannel(UpdateChannel channel)
    {
        if (_settings.UpdateChannel == channel)
            return;
        _settings.UpdateChannel = channel;
        _settings.UpdatesAsked = null;
        SaveSettings();
        if (_updateCancel is not null || _inPlace is not null)
            return; // the one that is running is finished first
        _update = null;
        _updateText = null;
        ShowUpdate();
    }

    /// <summary>Shows a page or a file with the program that the system has for it. Without one nothing happens.</summary>
    private static void Browse(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}
