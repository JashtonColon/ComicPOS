using ComicPos.Core.Models;

namespace ComicPos.Core.Services;

public interface IEmailService
{
    void SendFocReport(List<FocReportEntry> entries, EmailSettings settings);

    // A plain-text email to anyone (customer notices, 2026-12-11).
    void Send(string to, string subject, string body, EmailSettings settings);
}
