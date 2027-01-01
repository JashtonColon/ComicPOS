using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ComicPos.Core;

namespace ComicPos.Web.Services;

// Self-update from this repo's GitHub Releases (2026-12-03: "not that you
// need to go to github every time"). Checks on start and every 6 hours,
// downloads a newer release in the background, verifies it against the
// SHA-256 GitHub publishes for the file, unpacks it into the data folder,
// and MainLayout shows "ready - restart & update".
//
// Installing is one click, never silent: a restart mid-sale would lose the
// cart. The running exe can't overwrite itself on Windows, so Apply writes
// a small script that waits for this process to exit, copies the new files
// over the app folder (data lives elsewhere - %LOCALAPPDATA%\ComicPos - so
// it is never touched) and starts the app again.
//
// Off under `dotnet run` (Development) and when COMICPOS_NO_UPDATE=1.
public class UpdateService : BackgroundService
{
    private const string Repo = "JashtonColon/ComicPOS";
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    private readonly ILogger<UpdateService> _logger;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly bool _enabled;

    public UpdateService(ILogger<UpdateService> logger, IHostApplicationLifetime lifetime, IWebHostEnvironment env)
    {
        _logger = logger;
        _lifetime = lifetime;
        _enabled = !env.IsDevelopment() && Environment.GetEnvironmentVariable("COMICPOS_NO_UPDATE") != "1";
        // Only the release workflow stamps a version (-p:Version=<tag>); `dotnet run`
        // has none and .NET reports 1.0.0, which read as "still version 1".
        VersionText = env.IsDevelopment() ? "dev build (from source)" : CurrentVersionText;
    }

    // What the sidebar corner shows.
    public string VersionText { get; }

    public static Version CurrentVersion { get; } = Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0);
    public static string CurrentVersionText => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(CurrentVersion.Build, 0)}";

    // Set once a newer release is downloaded, checked and unpacked.
    public string? ReadyVersion { get; private set; }
    public string? Status { get; private set; }
    // Why the last check failed; null when it worked. Lets Settings' "Check for
    // updates" tell "couldn't check" from "you're up to date" (2027-01-01).
    public string? LastError { get; private set; }
    public event Action? Changed;

    private string? _readyFolder;
    private readonly SemaphoreSlim _checking = new(1, 1); // the 6-hourly check and the Sunday one never download at once

    public bool Enabled => _enabled;

    // Looks for a newer release now and downloads it (2026-12-20: the Sunday
    // run updates before it scans). True when one is ready to install.
    // Failures (offline, GitHub down) are logged, kept in LastError, and read as "no update".
    public async Task<bool> CheckNowAsync(CancellationToken ct)
    {
        if (!_enabled) return false;
        await _checking.WaitAsync(ct);
        try
        {
            LastError = null;
            if (ReadyVersion == null) await CheckAndDownload(ct);
        }
        // Asks our own token, not the exception type: HttpClient reports a timeout as
        // a cancellation too, which used to escape and end the 6-hourly checks.
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LastError = ex.Message;
            _logger.LogWarning("Update check failed: {Message}", ex.Message);
            SetStatus(null);
        }
        finally { _checking.Release(); }
        return ReadyVersion != null;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled) return;
        try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested && ReadyVersion == null)
        {
            // Offline, GitHub down, rate limit: logged, and tried again next round.
            try { await CheckNowAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            try { await Task.Delay(CheckEvery, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task CheckAndDownload(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ComicPOS-Updater"); // GitHub's API requires one
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct));
        var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var latest) || Normalize(latest) <= Normalize(CurrentVersion)) return;

        var asset = doc.RootElement.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => (a.GetProperty("name").GetString() ?? "").EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase));
        if (asset.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"{tag} is out, but its Windows download isn't there yet");
        var url = asset.GetProperty("browser_download_url").GetString()!;
        if (!url.StartsWith($"https://github.com/{Repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"unexpected download address {url}");
        var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null; // "sha256:<hex>"

        SetStatus($"Downloading Comic POS {tag}...");
        var folder = Path.Combine(ComicPosPaths.DataFolder, "Updates", tag);
        var zip = folder + ".zip";
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        await using (var file = File.Create(zip))
        await using (var body = await http.GetStreamAsync(url, ct))
            await body.CopyToAsync(file, ct);

        if (digest is { Length: > 7 } && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            await using var read = File.OpenRead(zip);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(read, ct));
            if (!actual.Equals(digest[7..], StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(zip);
                throw new InvalidOperationException($"download of {tag} didn't match GitHub's checksum - discarded");
            }
        }

        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        ZipFile.ExtractToDirectory(zip, folder); // refuses entries that would land outside the folder
        File.Delete(zip);
        var app = Path.Combine(folder, "ComicPOS");
        if (!File.Exists(Path.Combine(app, "ComicPos.Web.exe")))
            throw new InvalidOperationException($"{tag} zip has no ComicPOS\\ComicPos.Web.exe");

        _readyFolder = app;
        ReadyVersion = tag;
        SetStatus(null);
        _logger.LogInformation("Comic POS {Tag} downloaded and ready to install.", tag);
    }

    // 1.0.1 and 1.0.1.0 are the same version.
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    public void ApplyAndRestart()
    {
        if (_readyFolder == null) return;
        var target = AppContext.BaseDirectory.TrimEnd('\\');
        var script = Path.Combine(ComicPosPaths.DataFolder, "Updates", "apply-update.cmd");
        var log = Path.Combine(ComicPosPaths.DataFolder, "Updates", "update.log");
        // Our own window closes with this process, so the new version opens it again.
        // A page in a normal browser stays open and reloads itself: no second one then.
        // Cleared, not just left out: this process may have been started with it set.
        var noBrowser = AppWindow.IsOpen ? "" : "1";
        // Waits for this process to exit, copies the new files over (robocopy
        // codes 0-7 are success), and restarts. Starts the app again even if
        // the copy failed, so the store is never left with nothing running.
        File.WriteAllText(script, $"""
            @echo off
            :wait
            tasklist /FI "PID eq {Environment.ProcessId}" 2>nul | find "{Environment.ProcessId}" >nul && (timeout /t 1 /nobreak >nul & goto wait)
            robocopy "{_readyFolder}" "{target}" /E /R:10 /W:1 /NP > "{log}"
            set COMICPOS_NO_BROWSER={noBrowser}
            start "" "{target}\ComicPos.Web.exe"
            """);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        _logger.LogInformation("Installing {Tag}: restarting.", ReadyVersion);
        _lifetime.StopApplication();
    }

    private void SetStatus(string? status)
    {
        Status = status;
        Changed?.Invoke();
    }
}
