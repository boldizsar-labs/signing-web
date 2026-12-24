using System.Security.Claims;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Sessions;

public sealed class ResultModel(
    AppDbContext db,
    SigningOrchestrator orchestrator,
    SettingsService settingsService,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public SigningSession Session { get; private set; } = default!;
    public List<OutputEntryView> OutputEntries { get; private set; } = [];
    public int RetentionHours { get; private set; } = 24;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct = default)
    {
        Guid userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        var session = await db.SigningSessions
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId && !s.IsDeleted && !s.IsTestSession, ct);

        if (session is null)
        {
            return RedirectToPage("/Index");
        }

        if (session.Status is SessionStatus.InProgress or SessionStatus.AwaitingApproval)
        {
            return RedirectToPage("/Sessions/Wait", new { id });
        }

        Session = session;
        OutputEntries = SessionOutputHelper.BuildOutputEntries(session);
        RetentionHours = (await settingsService.GetAsync(ct)).RetentionHours;
        return Page();
    }

    public async Task<IActionResult> OnPostDeleteNowAsync(Guid id, CancellationToken ct = default)
    {
        Guid userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await orchestrator.DeleteSessionNowAsync(id, userId, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        TempData["StatusMessage"] = localizer["A hitelesített dokumentumok azonnal törlésre kerültek."].Value;
        return RedirectToPage("/Index");
    }
}
