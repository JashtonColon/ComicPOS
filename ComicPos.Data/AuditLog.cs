using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class AuditLog : IAuditLog
{
    private readonly ComicDbContext _db;
    public AuditLog(ComicDbContext db) => _db = db;

    // Its own save, so an entry never rides along with (or is lost with) half a change.
    public void Write(string? worker, string action, string? details = null)
    {
        _db.AuditEntries.Add(new AuditEntry { Worker = worker, Action = action, Details = details });
        _db.SaveChanges();
    }

    public List<AuditEntry> Recent(DateTime since, string? search = null)
    {
        var q = _db.AuditEntries.AsNoTracking().Where(a => a.At >= since);
        var s = search?.Trim();
        if (!string.IsNullOrEmpty(s))
            q = q.Where(a => EF.Functions.Like(a.Worker!, $"%{s}%") || EF.Functions.Like(a.Action, $"%{s}%") || EF.Functions.Like(a.Details!, $"%{s}%"));
        return q.OrderByDescending(a => a.Id).Take(1000).ToList();
    }
}
