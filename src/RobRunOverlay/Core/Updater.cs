using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Velopack;
using Velopack.Sources;

namespace RobRunOverlay.Core;

/// <summary>Where the overlay keeps its files, and which version it is.</summary>
public static class AppInfo
{
    /// <summary>
    /// An installed copy keeps its data in %APPDATA%\RobRunOverlay: the program folder is replaced by every update and
    /// removed on uninstall. A copy run straight from a folder (a build, or the old app\ folder) keeps data\ next to the exe.
    /// </summary>
    public static string DataDir(bool installed) => installed
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RobRunOverlay")
        : Path.Combine(AppContext.BaseDirectory, "data");

    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            int plus = v.IndexOf('+');   // the SDK appends the git commit
            return plus > 0 ? v[..plus] : v;
        }
    }

    /// <summary>The public GitHub repo releases are published to (UpdateRepo in the project file). Empty = updates off.</summary>
    public static string UpdateRepo => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "UpdateRepo")?.Value ?? "";
}

public enum UpdateState { NotInstalled, Idle, Checking, Downloading, UpToDate, Ready, Failed }

/// <summary>
/// Checks the release page, downloads a newer version in the background and leaves it ready. It is never installed
/// while you play: it goes in at the next start (VelopackApp does that in Main), or when you press Restart and update.
/// </summary>
public sealed class Updater
{
    private readonly UpdateManager? _mgr;
    private readonly SemaphoreSlim _one = new(1, 1);
    private UpdateInfo? _info;

    public UpdateState State { get; private set; } = UpdateState.NotInstalled;
    public string? NewVersion { get; private set; }
    public string Notes { get; private set; } = "";
    public bool Installed { get; }

    /// <summary>Raised on a background thread.</summary>
    public event Action? Changed;

    /// <param name="folder">A folder to read releases from instead of GitHub (tests only).</param>
    public Updater(string? folder = null)
    {
        string repo = AppInfo.UpdateRepo;
        try
        {
            IUpdateSource source = folder != null
                ? new SimpleFileSource(new DirectoryInfo(folder))
                : new GithubSource(repo.Length > 0 ? repo : "https://github.com/none/none", null, false);
            var mgr = new UpdateManager(source);
            Installed = mgr.IsInstalled;
            if (Installed && (folder != null || repo.Length > 0)) { _mgr = mgr; State = UpdateState.Idle; }
        }
        catch (Exception ex) { Log.Write("update: " + ex.Message); }
    }

    public string StatusText => State switch
    {
        UpdateState.NotInstalled => Installed ? "This build has no update address." : "This copy isn't installed, so it can't update itself.",
        UpdateState.Checking => "Checking…",
        UpdateState.Downloading => $"Downloading {NewVersion}…",
        UpdateState.UpToDate => "You have the newest version.",
        UpdateState.Ready => $"Version {NewVersion} is ready. It installs next time you start the overlay.",
        UpdateState.Failed => "Couldn't reach the update page. It tries again later.",
        _ => "",
    };

    private void Set(UpdateState s) { State = s; try { Changed?.Invoke(); } catch (Exception ex) { Log.Write("update ui: " + ex.Message); } }

    /// <summary>First check shortly after start, then every 15 minutes (GitHub allows 60 questions an hour per address), while <paramref name="enabled"/> says so.</summary>
    public async Task RunAsync(Func<bool> enabled, CancellationToken ct)
    {
        if (_mgr == null) return;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), ct);
            while (!ct.IsCancellationRequested)
            {
                if (enabled()) await CheckAsync();
                await Task.Delay(TimeSpan.FromMinutes(15), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Looks for a newer version and downloads it. True when one is ready to install.</summary>
    public async Task<bool> CheckAsync()
    {
        if (_mgr == null) return false;
        await _one.WaitAsync();
        var before = (State, _info, NewVersion, Notes);
        try
        {
            Set(UpdateState.Checking);
            var info = await _mgr.CheckForUpdatesAsync();
            if (info == null)
            {
                Set(before._info != null ? UpdateState.Ready : UpdateState.UpToDate);
                return before._info != null;
            }
            if (before._info != null && before.NewVersion == info.TargetFullRelease.Version.ToString()) { Set(UpdateState.Ready); return true; }     // already here
            NewVersion = info.TargetFullRelease.Version.ToString();
            Notes = info.TargetFullRelease.NotesMarkdown ?? "";
            Set(UpdateState.Downloading);
            await _mgr.DownloadUpdatesAsync(info);
            _info = info;
            Log.Write($"update: {NewVersion} downloaded");
            Set(UpdateState.Ready);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("update: " + ex.Message);
            (_, _info, NewVersion, Notes) = before;   // a version already downloaded is still good
            Set(_info != null ? UpdateState.Ready : UpdateState.Failed);
            return false;
        }
        finally { _one.Release(); }
    }

    /// <summary>Installs the downloaded version once this process has exited, then starts it. The caller must quit now.</summary>
    public bool InstallAfterExit(bool restart, params string[] args)
    {
        if (_mgr == null || _info == null) return false;
        try { _mgr.WaitExitThenApplyUpdates(_info.TargetFullRelease, silent: true, restart: restart, restartArgs: args); return true; }
        catch (Exception ex) { Log.Write("update: " + ex.Message); return false; }
    }
}
