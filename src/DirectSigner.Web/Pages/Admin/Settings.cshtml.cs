using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Admin;

public sealed class SettingsModel(
    SettingsService settingsService,
    KeyCatalogService keyCatalog,
    AuditService audit,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public IReadOnlyList<string> AppearanceTemplates { get; private set; } = [];

    [BindProperty]
    public SettingsInput Input { get; set; } = new();

    public sealed class SettingsInput
    {
        [Display(Name = "Alapértelmezett aláírási szint")]
        public string DefaultSignatureLevel { get; set; } = "b-lt";

        [Range(1, 365, ErrorMessage = "1 és 365 nap közötti érték adható meg.")]
        [Display(Name = "„Hamarosan lejár” figyelmeztetés küszöbe (nap)")]
        public int ExpiringWarningDays { get; set; } = 30;

        [Range(1, 168, ErrorMessage = "1 és 168 óra közötti érték adható meg.")]
        [Display(Name = "Hitelesített fájlok tárolási ideje (óra)")]
        public int RetentionHours { get; set; } = 24;

        [Display(Name = "Látható aláíráskép sablonja")]
        public string? DefaultAppearanceTemplate { get; set; }

        [Display(Name = "Helyi aláíró program letöltési URL (Súgó oldalhoz)")]
        public string? LocalSignerDownloadUrl { get; set; }
    }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var settings = await settingsService.GetAsync(ct);
        Input = new SettingsInput
        {
            DefaultSignatureLevel = settings.DefaultSignatureLevel,
            ExpiringWarningDays = settings.ExpiringWarningDays,
            RetentionHours = settings.RetentionHours,
            DefaultAppearanceTemplate = settings.DefaultAppearanceTemplate,
            LocalSignerDownloadUrl = settings.LocalSignerDownloadUrl
        };
        AppearanceTemplates = (await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct)).AppearanceTemplates;
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct = default)
    {
        var current = await settingsService.GetAsync(ct);
        AppearanceTemplates = (await keyCatalog.GetCatalogAsync(current.ExpiringWarningDays, ct)).AppearanceTemplates;

        if (!ModelState.IsValid)
        {
            return Page();
        }

        await settingsService.UpdateAsync(
            Input.DefaultSignatureLevel,
            Input.ExpiringWarningDays,
            Input.RetentionHours,
            Input.DefaultAppearanceTemplate,
            Input.LocalSignerDownloadUrl,
            ct);

        await audit.LogAsync(
            AuditEvents.AdminSettingsChanged,
            null,
            User.Identity?.Name,
            $"Level={Input.DefaultSignatureLevel};WarningDays={Input.ExpiringWarningDays};RetentionHours={Input.RetentionHours};Appearance={Input.DefaultAppearanceTemplate}",
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
            ct: ct);

        TempData["StatusMessage"] = localizer["Rendszerbeállítások mentve."].Value;
        return RedirectToPage();
    }
}
