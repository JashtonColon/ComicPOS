using ComicPos.Core.Services;

namespace ComicPos.Web.Services;

// The Lunar & PRH scan, whether Sunday's (BackgroundJobsService) or the "Sync
// Lunar & PRH" button (2027-01-01: "when I run the scan then it gets register
// locked out, there is no real way of knowing if scan is done").
//
// The button used to run it inside the page. Locking the register throws the
// page away, so the progress and the result went with it - and the scan kept
// using that tab's database connection, which the next page then used at the
// same time (EF Core allows one user at a time; a clash stops the scan). Here it
// belongs to no page: its own connection, and static state that MainLayout shows
// on every screen, locked or not.
public static class NewBooksScan
{
    public sealed record Outcome(DateTime At, bool Ok, string Message, string? Trace);

    private static readonly object Gate = new();
    private static DateTime _lastNotify;

    public static bool Running { get; private set; }
    public static DateTime? StartedAt { get; private set; }
    public static string? Status { get; private set; }
    // The last finished scan, kept on screen until someone presses OK.
    public static Outcome? Last { get; private set; }
    public static bool LastSeen { get; private set; } = true;
    public static event Action? Changed;

    // The button. False = one is already running (or Check everything is, which syncs itself).
    public static bool Start(IServiceScopeFactory scopes, string startedBy)
    {
        if (!TryBegin()) return false;
        // Its own thread: it blocks on downloads for minutes, and the pages need the pool's.
        Task.Factory.StartNew(() =>
        {
            try
            {
                using var scope = scopes.CreateScope();
                Run(scope.ServiceProvider.GetRequiredService<IAutoFetchService>(), scope.ServiceProvider.GetRequiredService<IAuditLog>(), startedBy, "Lunar & PRH scan");
            }
            catch (Exception ex) { Finish(false, "Scan failed: " + ex.Message, null); } // Run reports its own; this is for the lines around it
        }, TaskCreationOptions.LongRunning);
        return true;
    }

    // Sunday's, on BackgroundJobsService's own thread.
    public static void RunNow(IAutoFetchService autoFetch, IAuditLog audit)
    {
        if (TryBegin()) Run(autoFetch, audit, "Comic POS", "Sunday new-books scan");
    }

    public static void MarkSeen() { LastSeen = true; Changed?.Invoke(); }

    private static bool TryBegin()
    {
        lock (Gate)
        {
            if (Running || FullCheckService.Running) return false;
            Running = true;
        }
        StartedAt = DateTime.Now;
        Status = null;
        LastSeen = true;
        Changed?.Invoke();
        return true;
    }

    private static void Run(IAutoFetchService autoFetch, IAuditLog audit, string by, string what)
    {
        try
        {
            audit.Write(by, what, "Started: checking Lunar & PRH for new books.");
            var r = autoFetch.CheckForNewIssues(SetStatus);
            var summary = $"{r.NewIssuesAdded:N0} new issue(s), {r.CoverVariantsAdded:N0} new cover(s), {r.CoverPicturesUpdated:N0} cover picture(s) updated"
                + (r.Errors.Count > 0 ? $"; {r.Errors.Count:N0} problem(s) - see checknow-debug.txt" : "");
            audit.Write(by, what, "Finished: " + summary + ".");
            // "sync stopped" / "refresh stopped": part of it didn't run, so don't call it a clean finish.
            var stopped = r.Errors.Where(e => e.Contains(" stopped:")).ToList();
            Finish(stopped.Count == 0, stopped.Count == 0 ? $"Scan finished: {summary}." : $"Scan finished, but part of it didn't run: {string.Join("; ", stopped.Take(3))}. {summary}.", r.Trace);
        }
        catch (Exception ex)
        {
            Finish(false, "Scan failed: " + ex.Message, null);
            try { audit.Write(by, what, "Failed: " + ex.Message); } catch { /* the banner already says so */ }
        }
    }

    private static void Finish(bool ok, string message, string? trace)
    {
        Last = new Outcome(DateTime.Now, ok, message, trace);
        LastSeen = false;
        Status = null;
        Running = false;
        Changed?.Invoke();
    }

    // Progress can come many times a second; the screens need ~2 a second.
    private static void SetStatus(string line)
    {
        Status = line;
        if (DateTime.UtcNow - _lastNotify < TimeSpan.FromMilliseconds(500)) return;
        _lastNotify = DateTime.UtcNow;
        Changed?.Invoke();
    }
}
