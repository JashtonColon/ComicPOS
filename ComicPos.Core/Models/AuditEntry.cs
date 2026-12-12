namespace ComicPos.Core.Models;

// One line of the audit log (2026-12-11): who did something that moves money
// or stock outside a normal sale - voids, returns, store credit by hand,
// stock counts, settings and worker changes.
public class AuditEntry
{
    public int Id { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public string? Worker { get; set; }
    public string Action { get; set; } = "";
    public string? Details { get; set; }
}
