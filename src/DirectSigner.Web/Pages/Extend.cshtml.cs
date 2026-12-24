using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using SignService.Client;
using ValidationResult = SignService.Client.ValidationResult;

namespace DirectSigner.Web.Pages;

public sealed class ExtendModel(
    UserManager<AppUser> userManager,
    SigningOrchestrator orchestrator,
    SignServiceClient signClient,
    KeyCatalogService keyCatalog,
    SettingsService settingsService,
    IOptions<StorageOptions> storage,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    [BindProperty]
    public IFormFile? Document { get; set; }

    [BindProperty]
    public Guid? DraftSessionId { get; set; }

    [BindProperty]
    public string TargetLevel { get; set; } = "b-lta";

    /// <summary>Chosen TSA profile; empty for the sign-service default.</summary>
    [BindProperty]
    public string? TsaProfile { get; set; }

    /// <summary>The profiles offered; the picker shows only when there is more than one.</summary>
    public IReadOnlyList<string> TsaProfiles { get; private set; } = [];
    public string? DefaultTsaProfile { get; private set; }

    public ValidationResult? Inspection { get; private set; }
    public string? ErrorMessage { get; set; }
    public int MaxFileSizeMb => storage.Value.MaxFileSizeMb;

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostInspectAsync(CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (Document is null || Document.Length == 0)
        {
            ErrorMessage = localizer["Válasszon ki egy kiterjesztendő PDF-et."];
            return Page();
        }

        if (Document.Length > (long)MaxFileSizeMb * 1024 * 1024)
        {
            ErrorMessage = localizer["A fájl legfeljebb {0} MB lehet.", MaxFileSizeMb];
            return Page();
        }

        SigningSession? draft = null;
        try
        {
            await using var stream = Document.OpenReadStream();
            draft = await orchestrator.CreateExtensionDraftAsync(user, Document.FileName, stream, ct);
            var doc = draft.Documents.Single();

            await using var fs = new FileStream(
                doc.StoredInputPath!, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            Inspection = await signClient.ValidateAsync(
                new UploadFile(doc.OriginalFileName, fs), ct: ct);

            if (Inspection.SignatureCount == 0)
            {
                await orchestrator.DeleteSessionNowAsync(
                    draft.Id, user.Id, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
                ErrorMessage = localizer["A feltöltött PDF nem tartalmaz aláírást, ezért nincs mit kiterjeszteni."];
                Inspection = null;
                return Page();
            }

            DraftSessionId = draft.Id;
            TargetLevel = "b-lta";
            TsaProfile = null;
            await LoadTsaProfilesAsync(ct);
            return Page();
        }
        catch (SignServiceException ex)
        {
            await CleanupDraftAsync(draft, user, ct);
            ErrorMessage = localizer["A dokumentum ellenőrzése nem sikerült: {0}", ex.Message];
            return Page();
        }
        catch (HttpRequestException)
        {
            await CleanupDraftAsync(draft, user, ct);
            ErrorMessage = localizer["A hitelesítő szolgáltatás nem érhető el."];
            return Page();
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            await CleanupDraftAsync(draft, user, ct);
            ErrorMessage = localizer["A dokumentum ellenőrzése időtúllépés miatt megszakadt."];
            return Page();
        }
        catch (UserErrorException ex)
        {
            await CleanupDraftAsync(draft, user, ct);
            ErrorMessage = ex.Message;
            return Page();
        }
    }

    public async Task<IActionResult> OnPostStartAsync(CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        if (!DraftSessionId.HasValue)
        {
            ErrorMessage = localizer["Nincs előkészített dokumentum; töltse fel újra a PDF-et."];
            return Page();
        }

        if (!string.IsNullOrWhiteSpace(TsaProfile))
        {
            await LoadTsaProfilesAsync(ct);
            if (!TsaProfiles.Contains(TsaProfile))
            {
                await CleanupDraftAsync(DraftSessionId, user, ct);
                DraftSessionId = null;
                ErrorMessage = localizer["A választott időbélyeg-szolgáltató nem érhető el; töltse fel újra a PDF-et."];
                return Page();
            }
        }

        try
        {
            await orchestrator.StartExtensionAsync(
                DraftSessionId.Value,
                user,
                TargetLevel,
                TsaProfile,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                ct);
            return RedirectToPage("/Sessions/Wait", new { id = DraftSessionId.Value });
        }
        catch (UserErrorException ex)
        {
            await CleanupDraftAsync(DraftSessionId, user, ct);
            DraftSessionId = null;
            ErrorMessage = ex.Message;
            return Page();
        }
        catch (SignServiceException ex)
        {
            await CleanupDraftAsync(DraftSessionId, user, ct);
            DraftSessionId = null;
            ErrorMessage = localizer["A kiterjesztés indítása nem sikerült: {0}", ex.Message];
            return Page();
        }
        catch (HttpRequestException)
        {
            await CleanupDraftAsync(DraftSessionId, user, ct);
            DraftSessionId = null;
            ErrorMessage = localizer["A hitelesítő szolgáltatás nem érhető el."];
            return Page();
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            await CleanupDraftAsync(DraftSessionId, user, ct);
            DraftSessionId = null;
            ErrorMessage = localizer["A kiterjesztés indítása időtúllépés miatt megszakadt."];
            return Page();
        }
    }

    private async Task LoadTsaProfilesAsync(CancellationToken ct)
    {
        var settings = await settingsService.GetAsync(ct);
        var catalog = await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct);
        TsaProfiles = catalog.TsaProfiles ?? [];
        DefaultTsaProfile = catalog.DefaultTsaProfile;
    }

    private async Task CleanupDraftAsync(SigningSession? draft, AppUser user, CancellationToken ct)
    {
        if (draft is null)
        {
            return;
        }

        try
        {
            await orchestrator.DeleteSessionNowAsync(
                draft.Id, user.Id, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        }
        catch
        {
            // Best effort: the draft cleanup worker will remove it later.
        }
    }

    private async Task CleanupDraftAsync(Guid? draftId, AppUser user, CancellationToken ct)
    {
        if (!draftId.HasValue)
        {
            return;
        }

        try
        {
            await orchestrator.DeleteSessionNowAsync(
                draftId.Value, user.Id, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
        }
        catch
        {
            // Best effort.
        }
    }
}
