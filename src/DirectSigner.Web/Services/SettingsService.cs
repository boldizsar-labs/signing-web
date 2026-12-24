using DirectSigner.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace DirectSigner.Web.Services;

public sealed class SettingsService(AppDbContext db)
{
    public async Task<SystemSettings> GetAsync(CancellationToken ct = default)
    {
        var settings = await db.SystemSettings.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (settings is not null)
        {
            return settings;
        }

        settings = new SystemSettings
        {
            Id = 1,
            DefaultSignatureLevel = "b-lt",
            ExpiringWarningDays = 30,
            RetentionHours = 24,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.SystemSettings.Add(settings);
        await db.SaveChangesAsync(ct);
        return settings;
    }

    public async Task UpdateAsync(
        string defaultSignatureLevel,
        int expiringWarningDays,
        int retentionHours,
        string? defaultAppearanceTemplate,
        string? localSignerDownloadUrl,
        CancellationToken ct = default)
    {
        var settings = await GetAsync(ct);
        settings.DefaultSignatureLevel = NormalizeLevel(defaultSignatureLevel);
        settings.ExpiringWarningDays = Math.Clamp(expiringWarningDays, 1, 365);
        settings.RetentionHours = Math.Clamp(retentionHours, 1, 168);
        settings.DefaultAppearanceTemplate = string.IsNullOrWhiteSpace(defaultAppearanceTemplate)
            ? null
            : defaultAppearanceTemplate.Trim();
        settings.LocalSignerDownloadUrl = string.IsNullOrWhiteSpace(localSignerDownloadUrl)
            ? null
            : localSignerDownloadUrl.Trim();
        settings.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    public static string NormalizeLevel(string? level) =>
        string.Equals(level, "b-lta", StringComparison.OrdinalIgnoreCase) ? "b-lta" : "b-lt";
}
