using System.Globalization;
using System.Security.Claims;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Sessions;

public sealed class WaitModel(
    AppDbContext db,
    SigningOrchestrator orchestrator,
    ApprovalTokenCache tokenCache,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public SigningSession Session { get; private set; } = default!;
    public ServiceSubmission? ActiveApproval { get; private set; }
    public string? ActiveLaunchUrl { get; private set; }
    public int TotalSteps { get; private set; }
    public int CurrentStep { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct = default)
    {
        Guid userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        try
        {
            Session = await orchestrator.RefreshSessionAsync(id, userId, waitSeconds: 0, isBackgroundPoll: false, ct);
        }
        catch (UserErrorException)
        {
            var deletedOrMissing = await db.SigningSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.UserId == userId, ct);
            if (deletedOrMissing is not null && deletedOrMissing.IsTestSession)
            {
                Session = deletedOrMissing;
                return Page();
            }
            return RedirectToPage("/Index");
        }

        if (!Session.IsTestSession &&
            Session.Status is SessionStatus.Completed or SessionStatus.PartiallyCompleted or SessionStatus.Failed)
        {
            return RedirectToPage("/Sessions/Result", new { id = Session.Id });
        }

        if (Session.Status == SessionStatus.Cancelled)
        {
            TempData["StatusMessage"] = localizer["A hitelesítési folyamat megszakítva."].Value;
            return RedirectToPage("/Index");
        }

        var ordered = Session.Submissions.OrderBy(s => s.SequenceOrder).ToList();
        TotalSteps = ordered.Count;
        ActiveApproval = ordered.FirstOrDefault(s => s.Status == SubmissionStatus.AwaitingApproval);
        CurrentStep = ActiveApproval?.SequenceOrder
            ?? ordered.FirstOrDefault(s => s.Status is SubmissionStatus.Queued or SubmissionStatus.Running)?.SequenceOrder
            ?? TotalSteps;

        if (ActiveApproval is not null && !string.IsNullOrWhiteSpace(ActiveApproval.ApprovalLink))
        {
            string? token = tokenCache.Get(userId, ActiveApproval.Id);
            if (!string.IsNullOrWhiteSpace(token))
            {
                ActiveLaunchUrl = ActiveApproval.ApprovalLink + "&token=" + Uri.EscapeDataString(token)
                    + "&lang=" + CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            }
        }

        return Page();
    }
}
