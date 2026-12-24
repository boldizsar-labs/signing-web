using Microsoft.AspNetCore.Identity;

namespace DirectSigner.Web.Data;

/// <summary>
/// Application user stored in PostgreSQL with ASP.NET Core Identity password hashing and lockout support.
/// </summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public string FullName { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; } = true;
    public bool PersonalSigningEnabled { get; set; }
    public string? ExpectedSignerIdentifier { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<UserAllowedStamp> AllowedStamps { get; set; } = [];
}

/// <summary>
/// Maps a user to a sign-service server-side stamp key name they are permitted to use.
/// </summary>
public sealed class UserAllowedStamp
{
    public Guid UserId { get; set; }
    public AppUser? User { get; set; }
    public string SigningKeyName { get; set; } = string.Empty;
}

/// <summary>
/// Admin-managed display metadata and visibility for a sign-service stamp key.
/// </summary>
public sealed class StampConfig
{
    public string SigningKeyName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsHidden { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Singleton global configuration editable from the Admin UI.
/// </summary>
public sealed class SystemSettings
{
    public int Id { get; set; } = 1;
    public string DefaultSignatureLevel { get; set; } = "b-lt";
    public int ExpiringWarningDays { get; set; } = 30;
    public int RetentionHours { get; set; } = 24;
    public string? DefaultAppearanceTemplate { get; set; }
    public string? LocalSignerDownloadUrl { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
