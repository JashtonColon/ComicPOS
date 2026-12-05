using System.Text.Json;
using ComicPos.Core;
using ComicPos.Core.Services;

namespace ComicPos.Web.Services;

// "Check everything" (2026-12-03: "check every old book, every upcoming book
// and every current book ... the final check"). One button on Repair Catalog
// runs the existing, tested steps in order:
//   1. Sync Lunar & PRH       - newest weeks/catalogs (current + upcoming)
//   2. Repair Catalog         - every archived Lunar week and PRH catalog
//                               against the catalog (local, no network for
//                               Lunar), structural fixes, Cover A, pictures
//   3. PRH book pages         - every PRH issue's page: variants and real
//                               barcodes (the hours-long part)
//   4. PRH pictures           - covers still without one, from PRH's CDN
//   5. JBK figures            - JBK International's products, prices, pictures
//   6. Final scan             - what is still wrong, for the summary
//
// App-wide, not tied to the page: it keeps running when you switch pages,
// the register locks, or the tab closes. Progress (the next step, and which
// PRH issues are done) is saved to full-check.json, so Stop, a Wi-Fi drop or
// a restart resumes instead of starting the hours over.
//
// A developer's own copy can add steps in FullCheckService.Local.cs, which
// .gitignore keeps out of GitHub and so out of every release (2026-12-03:
// "only me locally ... include everything possible"). It implements
// AddLocalSteps and inserts into the list; the final scan stays last.
public partial class FullCheckService
{
    // Run returns true when the step ran to the end (false = stopped; it re-runs on Resume).
    private delegate bool StepRun(FullCheckService self, IAutoFetchService autoFetch, Progress p, CancellationToken token, Action<string> progress, out string line);
    private sealed record StepDef(string Name, StepRun Run);

    private static readonly List<StepDef> Steps = BuildSteps();
    public static readonly string[] StepNames = Steps.Select(s => s.Name).ToArray();

    private static List<StepDef> BuildSteps()
    {
        var steps = new List<StepDef>
        {
            new("Sync Lunar & PRH", (FullCheckService s, IAutoFetchService a, Progress p, CancellationToken t, Action<string> pr, out string l) => s.Sync(a, p, pr, out l)),
            new("Repair against the archive", (FullCheckService s, IAutoFetchService a, Progress p, CancellationToken t, Action<string> pr, out string l) => s.Repair(a, p, t, pr, out l)),
            new("PRH book pages", (FullCheckService s, IAutoFetchService a, Progress p, CancellationToken t, Action<string> pr, out string l) => s.BookPages(a, p, t, pr, out l)),
            new("PRH pictures", (FullCheckService s, IAutoFetchService a, Progress p, CancellationToken t, Action<string> pr, out string l) => s.Pictures(a, p, t, pr, out l)),
            new("JBK figures", (FullCheckService s, IAutoFetchService a, Progress p, CancellationToken t, Action<string> pr, out string l) => s.Figures(t, pr, out l)),
        };
        AddLocalSteps(steps);
        steps.Add(new("Final scan", (FullCheckService s, IAutoFetchService a, Progress p, CancellationToken t, Action<string> pr, out string l) => s.FinalScan(a, p, pr, out l)));
        return steps;
    }

    static partial void AddLocalSteps(List<StepDef> steps);

    // For a local step that returns an AutoFetchResult: log it, one summary line.
    private bool Finish(AutoFetchResult r, Progress p, CancellationToken token, out string line)
    {
        Log(p, r.Trace);
        line = $"{r.NewIssuesAdded:N0} issue(s) added, {r.CoverVariantsAdded:N0} cover(s) added, {r.CoversBackfilled:N0} picture(s){Errs(r)}";
        return !r.Stopped && !token.IsCancellationRequested;
    }

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<FullCheckService> _logger;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private DateTime _lastNotify;

    public FullCheckService(IServiceScopeFactory scopes, ILogger<FullCheckService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    // Read by BackgroundJobsService so the weekly sync never runs beside it.
    public static bool Running { get; private set; }
    public int Step { get; private set; }            // 1..StepNames.Length while running
    public string? Status { get; private set; }
    public List<string> Summary { get; private set; } = new();
    public string? LogPath { get; private set; }
    public DateTime? FinishedAt { get; private set; }
    public event Action? Changed;

    private static string ProgressPath => Path.Combine(ComicPosPaths.DataFolder, "full-check.json");

    private sealed class Progress
    {
        public DateTime StartedAt { get; set; }
        public int NextStep { get; set; } = 1;
        public HashSet<int> CheckedIssueIds { get; set; } = new();
        public List<string> Summary { get; set; } = new();
        public string? LogPath { get; set; }
    }

    // A run that was stopped or interrupted: where Resume would carry on.
    public (int NextStep, DateTime StartedAt, int IssuesChecked)? Unfinished
    {
        get
        {
            if (Running) return null;
            var p = Load();
            return p == null ? null : (p.NextStep, p.StartedAt, p.CheckedIssueIds.Count);
        }
    }

    public bool Start(bool resume)
    {
        lock (_gate)
        {
            if (Running) return false;
            Running = true;
        }
        var p = resume ? Load() : null;
        if (p == null)
        {
            p = new Progress { StartedAt = DateTime.Now };
            Directory.CreateDirectory(Path.Combine(ComicPosPaths.DataFolder, "Logs"));
            p.LogPath = Path.Combine(ComicPosPaths.DataFolder, "Logs", $"full-check-{p.StartedAt:yyyyMMdd-HHmm}.log");
        }
        Summary = p.Summary;
        LogPath = p.LogPath;
        FinishedAt = null;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        Save(p);
        Task.Factory.StartNew(() => Run(p, token), TaskCreationOptions.LongRunning);
        return true;
    }

    public void Stop()
    {
        _cts?.Cancel();
        SetStatus("Stopping after the current item...", force: true);
    }

    private void Run(Progress p, CancellationToken token)
    {
        try
        {
            while (p.NextStep <= StepNames.Length && !token.IsCancellationRequested)
            {
                Step = p.NextStep;
                var name = StepNames[Step - 1];
                SetStatus($"Step {Step} of {StepNames.Length}: {name}...", force: true);
                Log(p, $"===== Step {Step}: {name} - {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

                // A fresh scope (and so DbContext) per step: hours of work in
                // one context would keep everything it ever touched in memory.
                using var scope = _scopes.CreateScope();
                var autoFetch = scope.ServiceProvider.GetRequiredService<IAutoFetchService>();
                void Progress(string line) => SetStatus($"Step {Step} of {StepNames.Length}: {name} - {line}");

                var finished = Steps[Step - 1].Run(this, autoFetch, p, token, Progress, out var line);
                p.Summary.Add($"{Step}. {name}: {line}");
                Log(p, line);
                if (!finished)
                {
                    p.Summary.RemoveAt(p.Summary.Count - 1); // the step re-runs on Resume
                    Save(p);
                    SetStatus($"Stopped during step {Step} ({name}). Resume carries on from there.", force: true);
                    return;
                }
                p.NextStep++;
                Save(p);
            }

            if (p.NextStep > StepNames.Length)
            {
                File.Delete(ProgressPath); // done - nothing to resume
                FinishedAt = DateTime.Now;
                SetStatus(null, force: true);
            }
            else
            {
                SetStatus("Stopped between steps. Resume carries on from there.", force: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Check everything failed");
            Log(p, $"FAILED: {ex}");
            Save(p);
            SetStatus($"Stopped by an error in step {Step}: {ex.Message}. Resume tries that step again; the log has details.", force: true);
        }
        finally
        {
            Summary = p.Summary;
            Running = false;
            Changed?.Invoke();
        }
    }

    private bool Sync(IAutoFetchService autoFetch, Progress p, Action<string> progress, out string line)
    {
        var r = autoFetch.SyncDistributors(progress);
        Log(p, r.Trace);
        line = $"{r.NewIssuesAdded:N0} new issue(s), {r.CoverVariantsAdded:N0} new cover(s){Errs(r)}";
        return true;
    }

    private bool Repair(IAutoFetchService autoFetch, Progress p, CancellationToken token, Action<string> progress, out string line) =>
        Finish(autoFetch.RepairCatalog(progress, token), p, token, out line);

    private bool BookPages(IAutoFetchService autoFetch, Progress p, CancellationToken token, Action<string> progress, out string line)
    {
        var lastSave = DateTime.UtcNow;
        var r = autoFetch.CheckAllPrhBookPages(progress, token, p.CheckedIssueIds, id =>
        {
            p.CheckedIssueIds.Add(id);
            if (DateTime.UtcNow - lastSave > TimeSpan.FromSeconds(20)) { Save(p); lastSave = DateTime.UtcNow; }
        });
        Log(p, r.Trace);
        line = $"{p.CheckedIssueIds.Count:N0} issue(s) checked, {r.CoverVariantsAdded:N0} new cover(s), {r.CoversBackfilled:N0} real barcode(s){Errs(r)}";
        return !r.Stopped;
    }

    private bool Pictures(IAutoFetchService autoFetch, Progress p, CancellationToken token, Action<string> progress, out string line)
    {
        var r = autoFetch.BackfillCoversFromPrhImageCdn(progress, null, token);
        Log(p, r.Trace);
        line = $"{r.CoversBackfilled:N0} picture(s) found{Errs(r)}";
        return !r.Stopped;
    }

    // JBK saying no, or being offline, doesn't hold up the comic checks: the
    // step reports it and the next Update or Check everything tries again.
    private bool Figures(CancellationToken token, Action<string> progress, out string line)
    {
        using var scope = _scopes.CreateScope();
        try
        {
            var r = scope.ServiceProvider.GetRequiredService<ComicPos.Data.FigureService>().UpdateFromJbk(progress, token);
            line = r.Stopped ?? $"{r.Added:N0} new, {r.Updated:N0} updated";
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            line = "JBK not reached - " + ex.Message;
        }
        catch (OperationCanceledException) { line = "stopped"; }
        return !token.IsCancellationRequested;
    }

    private bool FinalScan(IAutoFetchService autoFetch, Progress p, Action<string> progress, out string line)
    {
        var scan = autoFetch.ScanCatalog(progress);
        Log(p, scan.Trace);
        var left = scan.Lines.Where(l => l.Detected > 0).Select(l => $"{l.Problem}: {l.Detected:N0}").ToList();
        line = left.Count == 0 ? "nothing left to fix" : "still open - " + string.Join("; ", left);
        return true;
    }

    private static string Errs(AutoFetchResult r) => r.Errors.Count == 0 ? "" : $", {r.Errors.Count:N0} problem(s) (see log)";

    private void SetStatus(string? status, bool force = false)
    {
        Status = status;
        // Progress lines can come many times a second; the page needs ~2 a second.
        if (!force && DateTime.UtcNow - _lastNotify < TimeSpan.FromMilliseconds(500)) return;
        _lastNotify = DateTime.UtcNow;
        Changed?.Invoke();
    }

    private static Progress? Load()
    {
        try { return File.Exists(ProgressPath) ? JsonSerializer.Deserialize<Progress>(File.ReadAllText(ProgressPath)) : null; }
        catch { return null; } // a damaged file just means "start fresh"
    }

    private static void Save(Progress p)
    {
        var tmp = ProgressPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(p));
        File.Move(tmp, ProgressPath, overwrite: true); // never a half-written file
    }

    private static void Log(Progress p, string? text)
    {
        if (p.LogPath == null || string.IsNullOrEmpty(text)) return;
        try { File.AppendAllText(p.LogPath, text + Environment.NewLine); } catch { /* the log is best effort */ }
    }
}
