using DirectSigner.Web.Data;

namespace DirectSigner.Web.Services;

public static class AuditEvents
{
    public const string LoginSuccess = "LOGIN_SUCCESS";
    public const string LoginFailed = "LOGIN_FAILED";
    public const string UserLockedOut = "USER_LOCKED";
    public const string PasswordChanged = "PASSWORD_CHANGED";
    public const string SigningStarted = "SIGNING_STARTED";
    public const string SigningCompleted = "SIGNING_COMPLETED";
    public const string ExtensionStarted = "EXTENSION_STARTED";
    public const string ExtensionCompleted = "EXTENSION_COMPLETED";
    public const string SigningFailed = "SIGNING_FAILED";
    public const string SigningCancelled = "SIGNING_CANCELLED";
    public const string DocumentDownloaded = "DOCUMENT_DOWNLOADED";
    public const string SessionDeletedNow = "SESSION_DELETED_NOW";
    public const string AdminUserChanged = "ADMIN_USER_CHANGED";
    public const string AdminStampChanged = "ADMIN_STAMP_CHANGED";
    public const string AdminSettingsChanged = "ADMIN_SETTINGS_CHANGED";
}

public sealed class AuditService(AppDbContext db)
{
    public async Task LogAsync(
        string eventType,
        Guid? userId,
        string? userName,
        string? targetInfo = null,
        string? fileSha256 = null,
        string? ipAddress = null,
        string? details = null,
        CancellationToken ct = default)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Timestamp = DateTimeOffset.UtcNow,
            UserId = userId,
            UserName = Truncate(userName, 100),
            EventType = Truncate(eventType, 60) ?? "UNKNOWN",
            TargetInfo = Truncate(targetInfo, 300),
            FileSha256 = Truncate(fileSha256, 64),
            IpAddress = Truncate(ipAddress, 64),
            Details = Truncate(details, 2000)
        });
        await db.SaveChangesAsync(ct);
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
