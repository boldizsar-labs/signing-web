using Microsoft.Extensions.Caching.Memory;

namespace DirectSigner.Web.Services;

/// <summary>
/// Holds short-lived personal signing approval tokens strictly in server memory.
/// Tokens are never written to the database or logs.
/// </summary>
public sealed class ApprovalTokenCache(IMemoryCache cache)
{
    private static readonly TimeSpan TokenTtl = TimeSpan.FromMinutes(30);

    public void Set(Guid userId, Guid submissionId, string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return;
        }
        cache.Set(Key(userId, submissionId), token, new MemoryCacheEntryOptions
        {
            SlidingExpiration = TokenTtl
        });
    }

    public string? Get(Guid userId, Guid submissionId) =>
        cache.TryGetValue(Key(userId, submissionId), out string? token) ? token : null;

    public void Remove(Guid userId, Guid submissionId) =>
        cache.Remove(Key(userId, submissionId));

    private static string Key(Guid userId, Guid submissionId) =>
        $"approval_token:{userId:N}:{submissionId:N}";
}
