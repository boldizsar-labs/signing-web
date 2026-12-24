using System.Security.Claims;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages;

public sealed class HistoryModel(
    AppDbContext db,
    SigningOrchestrator orchestrator,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public sealed record HistorySessionRow(
        SigningSession Session,
        List<OutputEntryView> Outputs,
        int DownloadableCount);

    public List<HistorySessionRow> Sessions { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        Guid userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var now = DateTimeOffset.UtcNow;

        var rawSessions = await db.SigningSessions
            .Include(s => s.Documents)
            .Where(s => s.UserId == userId &&
                        !s.IsDeleted &&
                        !s.IsTestSession &&
                        s.Status != SessionStatus.Draft &&
                        (s.ExpiresAt == null || s.ExpiresAt > now))
            .OrderByDescending(s => s.CreatedAt)
            .Take(50)
            .ToListAsync(ct);

        Sessions = rawSessions.Select(s =>
        {
            var outputs = SessionOutputHelper.BuildOutputEntries(s);
            return new HistorySessionRow(s, outputs, outputs.Count(o => o.CanDownload));
        }).ToList();
    }

    public async Task<IActionResult> OnPostDeleteNowAsync(Guid sessionId, CancellationToken ct = default)
    {
        Guid userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await orchestrator.DeleteSessionNowAsync(sessionId, userId, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        TempData["StatusMessage"] = localizer["A menet és fájljai azonnal törlésre kerültek."].Value;
        return RedirectToPage();
    }
}
