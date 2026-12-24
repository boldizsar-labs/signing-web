using DirectSigner.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Localization;
using SignService.Client;

namespace DirectSigner.Web.Services;

public sealed record StampDisplayItem(
    string SigningKeyName,
    string DisplayName,
    string? CommonName,
    string? Organization,
    string? Subject,
    string? Type,
    DateTimeOffset? NotAfter,
    bool IsHidden,
    bool IsExpired,
    bool IsExpiringSoon,
    string? DefaultAppearance);

public sealed record KeyCatalogSnapshot(
    IReadOnlyList<StampDisplayItem> Stamps,
    IReadOnlyList<SigningKeyInfo> PersonalKeys,
    IReadOnlyList<string> AppearanceTemplates,
    bool ServiceReachable,
    string? ErrorMessage,
    IReadOnlyList<string>? TsaProfiles = null,
    string? DefaultTsaProfile = null);

public sealed class KeyCatalogService(
    SignServiceClient client,
    AppDbContext db,
    IMemoryCache cache,
    ILogger<KeyCatalogService> logger,
    IStringLocalizer<SharedResource> localizer)
{
    private const string CacheKey = "sign_service_key_list";

    public void InvalidateCache() => cache.Remove(CacheKey);

    public async Task<KeyCatalogSnapshot> GetCatalogAsync(int expiringWarningDays, CancellationToken ct = default)
    {
        KeyList? keyList;
        try
        {
            keyList = await cache.GetOrCreateAsync(CacheKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
                return await client.GetKeysAsync(ct);
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or SignServiceException or TaskCanceledException)
        {
            logger.LogWarning(ex, "Could not fetch the key list from the sign-service");
            return new KeyCatalogSnapshot([], [], [], false, localizer["A hitelesítő szolgáltatás jelenleg nem érhető el."]);
        }

        if (keyList is null)
        {
            return new KeyCatalogSnapshot([], [], [], false, localizer["Üres válasz érkezett a hitelesítő szolgáltatástól."]);
        }

        var configs = await db.StampConfigs.AsNoTracking().ToDictionaryAsync(x => x.SigningKeyName, ct);
        var now = DateTimeOffset.UtcNow;
        var warningCutoff = now.AddDays(expiringWarningDays);

        var stamps = keyList.Keys
            .Where(k => !k.Approval)
            .Select(k =>
            {
                configs.TryGetValue(k.Name, out var cfg);
                var notAfter = k.Certificate?.NotAfter;
                bool isExpired = notAfter.HasValue && notAfter.Value <= now;
                bool isExpiringSoon = !isExpired && notAfter.HasValue && notAfter.Value <= warningCutoff;
                string defaultName = !string.IsNullOrWhiteSpace(k.Certificate?.CommonName)
                    ? k.Certificate.CommonName
                    : k.Name;
                string displayName = cfg is not null && !string.IsNullOrWhiteSpace(cfg.DisplayName)
                    ? cfg.DisplayName
                    : defaultName;

                return new StampDisplayItem(
                    k.Name,
                    displayName,
                    k.Certificate?.CommonName,
                    k.Certificate?.Organization,
                    k.Certificate?.Subject,
                    k.Type,
                    notAfter,
                    cfg?.IsHidden ?? false,
                    isExpired,
                    isExpiringSoon,
                    k.Appearance);
            })
            .OrderBy(s => s.IsExpired)
            .ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var personalKeys = keyList.Keys.Where(k => k.Approval).ToList();
        return new KeyCatalogSnapshot(stamps, personalKeys, keyList.AppearanceTemplates, true, null,
            keyList.TsaProfiles ?? [], keyList.DefaultTsaProfile);
    }

    public async Task<IReadOnlyList<StampDisplayItem>> GetAvailableStampsForUserAsync(
        Guid userId,
        int expiringWarningDays,
        CancellationToken ct = default)
    {
        var catalog = await GetCatalogAsync(expiringWarningDays, ct);
        if (!catalog.ServiceReachable)
        {
            return [];
        }

        var allowed = await db.UserAllowedStamps
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .Select(x => x.SigningKeyName)
            .ToHashSetAsync(ct);

        return catalog.Stamps
            .Where(s => !s.IsHidden && allowed.Contains(s.SigningKeyName))
            .ToList();
    }
}
