using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace DirectSigner.Web.Pages;

public sealed class IndexModel(
    UserManager<AppUser> userManager,
    AppDbContext db,
    SettingsService settingsService,
    KeyCatalogService keyCatalog,
    SigningOrchestrator orchestrator,
    IOptions<StorageOptions> storageOptions,
    IStringLocalizer<SharedResource> localizer,
    ILogger<IndexModel> logger) : PageModel
{
    public SigningSession DraftSession { get; private set; } = default!;
    public IReadOnlyList<StampDisplayItem> AvailableStamps { get; private set; } = [];
    public SystemSettings Settings { get; private set; } = default!;
    public bool CanPersonalSign { get; private set; }
    public bool ServiceReachable { get; private set; }
    public string? ServiceError { get; private set; }
    public int MaxFileSizeMb => storageOptions.Value.MaxFileSizeMb;
    public int MaxFilesPerSession => storageOptions.Value.MaxFilesPerSession;

    [BindProperty]
    public Guid DraftSessionId { get; set; }

    [BindProperty]
    public SigningMode SelectedMode { get; set; } = SigningMode.Seal;

    [BindProperty]
    public string? SelectedStampKey { get; set; }

    [BindProperty]
    public string SignatureLevel { get; set; } = "b-lt";

    [BindProperty]
    public bool VisibleSignature { get; set; }

    [BindProperty]
    public AsicGrouping AsicGrouping { get; set; } = AsicGrouping.SingleContainer;

    [BindProperty]
    [Display(Name = "Hitelesítési záradék hozzáadása")]
    public bool AddClause { get; set; }

    [BindProperty]
    [Display(Name = "Hitelesítési záradék")]
    public string? ClauseText { get; set; }

    [BindProperty]
    [Display(Name = "Záradék fájlneve")]
    public string ClauseFileName { get; set; } = "zaradek.txt";

    [BindProperty]
    [Display(Name = "Záradék elhelyezése")]
    public string ClauseMode { get; set; } = "annotation";

    public string? ActionError { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid? draftId = null, CancellationToken ct = default)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        await LoadPageDataAsync(user, draftId, ct);
        SignatureLevel = Settings.DefaultSignatureLevel;
        SelectedMode = AvailableStamps.Any(s => !s.IsExpired) || !CanPersonalSign
            ? SigningMode.Seal
            : SigningMode.Personal;
        SelectedStampKey ??= AvailableStamps.FirstOrDefault(s => !s.IsExpired)?.SigningKeyName;
        return Page();
    }

    public async Task<IActionResult> OnPostStartAsync(CancellationToken ct = default)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        await LoadPageDataAsync(user, DraftSessionId, ct);

        try
        {
            await orchestrator.StartSessionAsync(
                DraftSession.Id,
                user,
                SelectedMode,
                SelectedStampKey,
                SignatureLevel,
                VisibleSignature,
                AsicGrouping,
                HttpContext.Connection.RemoteIpAddress?.ToString(),
                clauseText: AddClause ? ClauseText : null,
                clauseFileName: AddClause ? ClauseFileName : null,
                clauseMode: AddClause ? ClauseMode : null,
                ct: ct);

            return RedirectToPage("/Sessions/Wait", new { id = DraftSession.Id });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            ActionError = SigningErrorMapper.Describe(ex, localizer, logger);
            return Page();
        }
    }

    private async Task LoadPageDataAsync(AppUser user, Guid? draftId, CancellationToken ct)
    {
        Settings = await settingsService.GetAsync(ct);

        if (!draftId.HasValue)
        {
            var latestDraft = await db.SigningSessions
                .Include(s => s.Documents)
                .Where(s => s.UserId == user.Id && s.Status == SessionStatus.Draft
                    && s.Operation == SessionOperation.Sign && !s.IsDeleted && !s.IsTestSession)
                .OrderByDescending(s => s.CreatedAt)
                .FirstOrDefaultAsync(ct);
            if (latestDraft is not null)
            {
                draftId = latestDraft.Id;
            }
        }

        DraftSession = await orchestrator.GetOrCreateDraftSessionAsync(user.Id, draftId, ct);
        CanPersonalSign = user.PersonalSigningEnabled && !string.IsNullOrWhiteSpace(user.ExpectedSignerIdentifier);

        var catalog = await keyCatalog.GetCatalogAsync(Settings.ExpiringWarningDays, ct);
        ServiceReachable = catalog.ServiceReachable;
        ServiceError = catalog.ErrorMessage;
        AvailableStamps = await keyCatalog.GetAvailableStampsForUserAsync(user.Id, Settings.ExpiringWarningDays, ct);
    }
}
