using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

// Manages the staff list used by the register's "who's working" PIN picker.
// Deliberately simple - no permission levels, no password hashing (see
// Worker.Pin's own comment for why) - this exists purely so sales and
// receipts can say who rang them up.
public interface IWorkerService
{
    List<Worker> GetActiveWorkers();
    List<Worker> GetAllWorkers();
    Worker AddWorker(string name, string pin);
    // Refuses to take away the last active manager.
    void SetManager(int workerId, bool isManager);
    void SetActive(int workerId, bool isActive);
    void UpdatePin(int workerId, string pin);
    // Not blank, and not another active worker's name (the register lists names to pick from).
    void Rename(int workerId, string name);

    // Returns the worker if workerId is active and pin matches, otherwise null.
    Worker? TryLogin(int workerId, string pin);

    // How long until this worker may try a PIN again after too many wrong
    // ones; null when they can try now.
    TimeSpan? PinLockedFor(int workerId);

    // Added 2026-11-27 after the store's full database reset (see
    // full-reset-2026-11-27.md) wiped the Workers table along with
    // everything else, and immediately hit the exact edge case
    // MainLayout.razor's own GatedRoutes comment had already flagged and
    // dismissed as "not a concern for an already-running store": with
    // zero workers, Settings is gated (requires a logged-in worker) but
    // there's no way to log in, and the only way to add a worker IS from
    // Settings - a real chicken-and-egg lockout once the Workers table is
    // genuinely empty, not just "all inactive."
    //
    // First-run sign-up (2026-12-03, replaces the seeded Admin/9876 worker,
    // whose PIN anyone reading this public repo knew). True when there are
    // no workers at all, or the only one is that old default - installs from
    // before this change get the sign-up screen once too.
    bool NeedsFirstRunSetup();

    // Creates the store's first worker (or turns the old default Admin into
    // them). PIN: 4-8 digits.
    Worker CompleteFirstRunSetup(string name, string pin);
}
