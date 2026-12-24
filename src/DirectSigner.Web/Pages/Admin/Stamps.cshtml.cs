using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Admin;

public sealed class StampsModel(
    AppDbContext db,
    KeyCatalogService keyCatalog,
    SettingsService settingsService,
    AuditService audit,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public KeyCatalogSnapshot Catalog { get; private set; } = default!;

    [BindProperty]
    public List<StampEditItem> Items { get; set; } = [];

    public sealed class StampEditItem
    {
        public string SigningKeyName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public bool IsHidden { get; set; }
    }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var settings = await settingsService.GetAsync(ct);
        Catalog = await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct);
        Items = Catalog.Stamps.Select(s => new StampEditItem
        {
            SigningKeyName = s.SigningKeyName,
            DisplayName = s.DisplayName,
            IsHidden = s.IsHidden
        }).ToList();
    }

    public IActionResult OnPostRefresh()
    {
        keyCatalog.InvalidateCache();
        TempData["StatusMessage"] = localizer["Kulcslista frissítve a hitelesítő szolgáltatásból."].Value;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken ct = default)
    {
        foreach (var item in Items)
        {
            if (string.IsNullOrWhiteSpace(item.SigningKeyName))
            {
                continue;
            }
            var existing = await db.StampConfigs.FindAsync([item.SigningKeyName], ct);
            if (existing is null)
            {
                db.StampConfigs.Add(new StampConfig
                {
                    SigningKeyName = item.SigningKeyName,
                    DisplayName = item.DisplayName.Trim(),
                    IsHidden = item.IsHidden,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }
            else
            {
                existing.DisplayName = item.DisplayName.Trim();
                existing.IsHidden = item.IsHidden;
                existing.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }

        await db.SaveChangesAsync(ct);
        keyCatalog.InvalidateCache();

        await audit.LogAsync(
            AuditEvents.AdminStampChanged,
            null,
            User.Identity?.Name,
            $"Seal settings saved ({Items.Count} items)",
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
            ct: ct);

        TempData["StatusMessage"] = localizer["Bélyegző-beállítások mentve."].Value;
        return RedirectToPage();
    }
}
