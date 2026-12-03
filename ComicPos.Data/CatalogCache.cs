using System.Collections.Concurrent;

namespace ComicPos.Data;

// Shared, read-only snapshots of the big catalog lists (2026-12-02: "pages
// feel slow to swap ... cache anything wherever possible"). New Books' list,
// Series Browse's cards and the catalog counts each take 0.2-0.4 s to build;
// cached, a page switch is instant and every open tab shares ONE copy.
//
// Never stale: ComicDbContext.SaveChanges bumps Version whenever series,
// issues, covers or archive files change, and an entry built under an older
// version is rebuilt on its next read. MaxAge only covers writes from outside
// this process (the WinForms app on the same database).
//
// Callers must treat what they get as read-only - it is shared.
public static class CatalogCache
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);
    private static long _version;
    private static readonly ConcurrentDictionary<string, (long Version, DateTime At, object Value)> Items = new();
    private static readonly ConcurrentDictionary<string, object> Locks = new();

    public static long Version => Interlocked.Read(ref _version);

    public static void Invalidate() => Interlocked.Increment(ref _version);

    public static T Get<T>(string key, Func<T> load) where T : notnull
    {
        if (TryFresh(key, out T value)) return value;
        lock (Locks.GetOrAdd(key, _ => new object()))
        {
            if (TryFresh(key, out value)) return value;
            // Version read BEFORE loading: a save during the load leaves this
            // entry tagged older, so the next read rebuilds it.
            var version = Version;
            value = load();
            Items[key] = (version, DateTime.UtcNow, value);
            return value;
        }
    }

    private static bool TryFresh<T>(string key, out T value)
    {
        if (Items.TryGetValue(key, out var e) && e.Version == Version && DateTime.UtcNow - e.At < MaxAge && e.Value is T v)
        {
            value = v;
            return true;
        }
        value = default!;
        return false;
    }
}
