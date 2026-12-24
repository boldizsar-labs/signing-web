namespace DirectSigner.Web.Data;

/// <summary>
/// Represents one user signing/sealing workflow from draft upload through completion and 24-hour retention.
/// </summary>
public sealed class SigningSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public AppUser? User { get; set; }

    public SigningMode Mode { get; set; } = SigningMode.Seal;
    public SessionOperation Operation { get; set; } = SessionOperation.Sign;
    public string SigningKeyName { get; set; } = string.Empty;
    public string? SigningDisplayName { get; set; }
    public string SignatureLevel { get; set; } = "b-lt";
    public bool VisibleSignature { get; set; }
    public AsicGrouping AsicGrouping { get; set; } = AsicGrouping.SingleContainer;
    public string? ClauseText { get; set; }
    public string? ClauseFileName { get; set; }
    public string? ClauseMode { get; set; }
    public string? TsaProfile { get; set; }
    public SessionStatus Status { get; set; } = SessionStatus.Draft;

    public bool IsTestSession { get; set; }
    public bool IsDeleted { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }

    public List<ServiceSubmission> Submissions { get; set; } = [];
    public List<SessionDocument> Documents { get; set; } = [];
}

/// <summary>
/// One remote call to sign-service (either a PAdES batch or an ASiC-E job) within a session.
/// Note: the approval token itself is NEVER persisted here or in logs; it lives only in IMemoryCache.
/// </summary>
public sealed class ServiceSubmission
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public SigningSession? Session { get; set; }

    public int SequenceOrder { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public SubmissionKind Kind { get; set; }

    public Guid? RemoteBatchId { get; set; }
    public Guid? RemoteJobId { get; set; }
    public SubmissionStatus Status { get; set; } = SubmissionStatus.Pending;

    public string? ApprovalLink { get; set; }
    public DateTimeOffset? ApprovalExpiresAt { get; set; }
    public string? ErrorMessage { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<SessionDocument> Documents { get; set; } = [];
}

/// <summary>
/// A file uploaded in a session (input draft and resulting signed file or ASiC-E container output).
/// </summary>
public sealed class SessionDocument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public SigningSession? Session { get; set; }
    public Guid? SubmissionId { get; set; }
    public ServiceSubmission? Submission { get; set; }

    public string OriginalFileName { get; set; } = string.Empty;
    public bool IsPdf { get; set; }
    public long FileSizeBytes { get; set; }
    public string InputSha256 { get; set; } = string.Empty;
    public string? StoredInputPath { get; set; }

    public Guid? RemoteJobId { get; set; }
    public string? OutputFileName { get; set; }
    public string? StoredOutputPath { get; set; }
    public string? OutputSha256 { get; set; }

    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Security and compliance audit entry for logins, signings, downloads, deletions, and admin actions.
/// </summary>
public sealed class AuditLog
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;
    public Guid? UserId { get; set; }
    public string? UserName { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string? TargetInfo { get; set; }
    public string? FileSha256 { get; set; }
    public string? IpAddress { get; set; }
    public string? Details { get; set; }
}
