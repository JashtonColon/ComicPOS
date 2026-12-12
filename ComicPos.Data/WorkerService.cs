using ComicPos.Core.Models;
using ComicPos.Core.Services;

namespace ComicPos.Data;

public class WorkerService : IWorkerService
{
    private readonly ComicDbContext _db;

    public WorkerService(ComicDbContext db)
    {
        _db = db;
    }

    public List<Worker> GetActiveWorkers() =>
        _db.Workers.Where(w => w.IsActive).OrderBy(w => w.Name).ToList();

    public List<Worker> GetAllWorkers() =>
        _db.Workers.OrderBy(w => w.Name).ToList();

    public Worker AddWorker(string name, string pin)
    {
        var trimmedPin = pin.Trim();

        // The PIN's only job is to confirm "this is really you" when picking
        // a name off the register's worker list (see Worker.Pin's comment) -
        // it only does that if the PIN actually picks out one worker. Two
        // active workers sharing a PIN would let whoever knows it log sales
        // under either name just by choosing the other one from the list,
        // so this is caught here rather than discovered later on a receipt.
        if (_db.Workers.Any(w => w.IsActive && w.Pin == trimmedPin))
            throw new InvalidOperationException("Another active worker already uses that PIN. Pick a different one.");

        // The first worker runs the store.
        var worker = new Worker { Name = name.Trim(), Pin = trimmedPin, IsActive = true, IsManager = !_db.Workers.Any() };
        _db.Workers.Add(worker);
        _db.SaveChanges();
        return worker;
    }

    public void SetActive(int workerId, bool isActive)
    {
        var worker = _db.Workers.Find(workerId);
        if (worker == null) return;
        if (!isActive && worker.IsManager && !_db.Workers.Any(o => o.Id != workerId && o.IsActive && o.IsManager))
            throw new InvalidOperationException("That's the last manager - make someone else a manager first.");

        worker.IsActive = isActive;
        _db.SaveChanges();
    }

    public void UpdatePin(int workerId, string pin)
    {
        var worker = _db.Workers.Find(workerId);
        if (worker == null) return;

        var trimmedPin = pin.Trim();
        if (trimmedPin.Length == 0)
            throw new InvalidOperationException("Enter a PIN.");
        // Same one-PIN-one-worker rule as AddWorker, ignoring this worker's own row.
        if (_db.Workers.Any(w => w.Id != workerId && w.IsActive && w.Pin == trimmedPin))
            throw new InvalidOperationException("Another active worker already uses that PIN. Pick a different one.");

        worker.Pin = trimmedPin;
        _db.SaveChanges();
    }

    // 2026-12-06. Sales don't store who rang them up, so nothing else changes;
    // End of Day keeps the name a drawer count was done under (history).
    public void Rename(int workerId, string name)
    {
        var worker = _db.Workers.Find(workerId);
        if (worker == null) return;

        var trimmed = name.Trim();
        if (trimmed.Length == 0)
            throw new InvalidOperationException("Enter a name.");
        var lower = trimmed.ToLower();
        if (_db.Workers.Any(w => w.Id != workerId && w.IsActive && w.Name.ToLower() == lower))
            throw new InvalidOperationException("Another active worker already has that name.");

        worker.Name = trimmed;
        _db.SaveChanges();
    }

    public Worker? TryLogin(int workerId, string pin)
    {
        var worker = _db.Workers.Find(workerId);
        if (worker == null || !worker.IsActive) return null;
        if (PinLockedFor(workerId) != null) return null;

        var key = PinKey(workerId);
        lock (WrongPins)
        {
            if (worker.Pin == pin.Trim()) { WrongPins.Remove(key); return worker; }
            var fails = WrongPins.GetValueOrDefault(key).Fails + 1;
            var wait = fails < MaxWrongPins ? TimeSpan.Zero
                : TimeSpan.FromSeconds(Math.Min(300, 30 * Math.Pow(2, fails - MaxWrongPins)));
            WrongPins[key] = (fails, DateTime.UtcNow + wait);
            return null;
        }
    }

    // A 4-digit PIN is 10,000 guesses (2026-12-06): after 5 wrong in a row a
    // worker waits 30 s before the next try, doubling each time after, up to
    // 5 minutes. Kept for the whole app (static), so reloading the page or
    // opening another tab doesn't reset it; a right PIN does. Keyed by data
    // folder too, so two stores (or tests) never share a count.
    private const int MaxWrongPins = 5;
    private static readonly Dictionary<string, (int Fails, DateTime Until)> WrongPins = new();
    private static string PinKey(int workerId) => $"{ComicPos.Core.ComicPosPaths.DataFolder}|{workerId}";

    public TimeSpan? PinLockedFor(int workerId)
    {
        lock (WrongPins)
        {
            var left = WrongPins.GetValueOrDefault(PinKey(workerId)).Until - DateTime.UtcNow;
            return left > TimeSpan.Zero ? left : null;
        }
    }

    // The Admin/9876 worker older installs were seeded with.
    private bool OnlyOldDefaultWorker(out Worker? admin)
    {
        var all = _db.Workers.Take(2).ToList();
        admin = all.Count == 1 && all[0].Name == "Admin" && all[0].Pin == "9876" ? all[0] : null;
        return admin != null;
    }

    public void SetManager(int workerId, bool isManager)
    {
        var w = _db.Workers.Find(workerId) ?? throw new InvalidOperationException("That worker is gone.");
        if (!isManager && w.IsManager && !_db.Workers.Any(o => o.Id != workerId && o.IsActive && o.IsManager))
            throw new InvalidOperationException("Someone has to stay a manager, or nobody could open Settings.");
        w.IsManager = isManager;
        _db.SaveChanges();
    }

    public bool NeedsFirstRunSetup() => !_db.Workers.Any() || OnlyOldDefaultWorker(out _);

    public Worker CompleteFirstRunSetup(string name, string pin)
    {
        name = name.Trim();
        pin = pin.Trim();
        if (name.Length == 0) throw new InvalidOperationException("Enter your name.");
        if (pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit))
            throw new InvalidOperationException("The PIN must be 4 to 8 digits.");
        if (!NeedsFirstRunSetup())
            throw new InvalidOperationException("This store is already set up - add workers from Settings.");

        if (OnlyOldDefaultWorker(out var admin))
        {
            admin!.Name = name;
            admin.Pin = pin;
            admin.IsActive = true;
            admin.IsManager = true;
            _db.SaveChanges();
            return admin;
        }
        return AddWorker(name, pin);
    }
}
