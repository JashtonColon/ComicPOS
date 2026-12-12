using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

public interface IAuditLog
{
    void Write(string? worker, string action, string? details = null);
    // Newest first; search matches the worker, action or details.
    List<AuditEntry> Recent(DateTime since, string? search = null);
}
