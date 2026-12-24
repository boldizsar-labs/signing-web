namespace SignService.Client;

/// <summary>Job status as the service reports it.</summary>
public enum JobStatus { Queued, Running, Done, Failed, AwaitingApproval }

/// <summary>A file to upload: the name goes into the job, the approval screen and ASiC containers.</summary>
public sealed record UploadFile(string FileName, Stream Content);

public sealed record Job(
    Guid Id,
    JobStatus Status,
    string? Level,
    int Attempts,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    string? Error,
    string? ResultUrl,
    string? OutputSha256,
    string? Input,
    string? Output,
    string? SigningKey,
    string? OnBehalfOf,
    string? ExpectedSigner,
    DateTimeOffset? ExpiresAt,
    string? ExpiryReason,
    Approval? Approval,
    Guid? BatchId,
    string? Format,
    string? TsaProfile = null)
{
    public bool IsFinished => Status is JobStatus.Done or JobStatus.Failed;
}

/// <summary>
/// A pending approval. Token is only present in the submission's response (or a renewed one); the local signing
/// program is started with <see cref="LaunchUrl"/>.
/// </summary>
public sealed record Approval(string? Phase, DateTimeOffset? ExpiresAt, string? Link, string? QrUrl, string? Token)
{
    /// <summary>The sign-client:// link with the token; null without a token.</summary>
    public string? LaunchUrl => Link is null || Token is null ? null : Link + "&token=" + Uri.EscapeDataString(Token);
}

/// <param name="Status">OPEN while any job is unfinished, then DONE (failed jobs included).</param>
public sealed record Batch(
    Guid Id,
    string Status,
    int Total,
    Dictionary<string, long> Counts,
    Approval? Approval,
    List<Job> Jobs)
{
    public bool IsFinished => Status == "DONE";
}

/// <param name="DefaultTsaProfile">TSA profile of an extension that names none; null without a TSA.</param>
/// <param name="TsaProfiles">The profiles an extension may choose, the default first.</param>
public sealed record KeyList(List<SigningKeyInfo> Keys, List<string> AppearanceTemplates,
    string? DefaultTsaProfile = null, List<string>? TsaProfiles = null);

/// <param name="Approval">Signs only through a job, after a person approves; no certificate until then.</param>
/// <param name="Appearance">The key's default visible signature template, null: invisible.</param>
/// <param name="TsaProfile">The TSA profile of its B-T and higher signatures; null without a TSA.</param>
public sealed record SigningKeyInfo(string Name, string? Type, bool Approval, CertificateInfo? Certificate,
    string? Appearance, string? TsaProfile = null);

public sealed record CertificateInfo(string? CommonName, string? Organization, string Subject, string Issuer,
    string? SerialNumber, string Sha256, DateTimeOffset NotBefore, DateTimeOffset NotAfter);

/// <summary>What a synchronous signature returned besides the signed file.</summary>
public sealed record SignedInfo(DateTimeOffset? ExpiresAt, string? ExpiryReason);

/// <summary>Event POSTed to the client's callback URL.</summary>
public sealed record CallbackEvent(
    Guid EventId,
    string Type,
    Guid? JobId,
    Guid? BatchId,
    string? IdempotencyKey,
    string? Status,
    string? Error,
    string? ApprovalLink,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? FinishedAt,
    int? Total,
    int? Done,
    int? Failed);

public sealed record ValidationResult(
    string? DocumentName,
    string? Container,
    DateTimeOffset ValidationTime,
    bool Offline,
    string? Policy,
    int SignatureCount,
    string? Indication,
    List<SignatureResult> Signatures);

public sealed record SignatureResult(
    string Id,
    string? Indication,
    string? SubIndication,
    string? Format,
    string? Qualification,
    SignerInfo? Signer,
    DateTimeOffset? ClaimedSigningTime,
    DateTimeOffset? BestSignatureTime,
    List<TimestampInfo> Timestamps,
    DateTimeOffset? ExpiresAt,
    string? ExpiryReason,
    PdfInfo? Pdf,
    List<string>? SignedDocuments,
    List<string> Errors,
    List<string> Warnings,
    List<string> Infos);

public sealed record SignerInfo(string? Name, string? Subject, string? Issuer, string? SerialNumber,
    string? CertificateSha256, DateTimeOffset? NotAfter);

public sealed record TimestampInfo(string? Type, DateTimeOffset? ProductionTime, string? ProducedBy,
    string? Qualification, string? Indication);

public sealed record PdfInfo(bool CoversWholeDocument, bool ModificationsDetected, List<int> ChangedPages,
    List<string> Changes);

/// <summary>Options of a signature, sent as request headers.</summary>
public sealed class SignOptions
{
    /// <summary>The sign-service key name (see <see cref="SignServiceClient.GetKeysAsync"/>).</summary>
    public string? SigningKey { get; init; }

    /// <summary>
    /// Visible signature: a template name, optionally with "; page=N|last; x=..; y=.." (points, top left);
    /// "none" for an invisible one; null for the key's default.
    /// </summary>
    public string? Appearance { get; init; }

    /// <summary>"serialNumber:&lt;subject serialNumber&gt;" or "sha256:&lt;certificate SHA-256 hex&gt;".</summary>
    public string? ExpectedSigner { get; init; }

    /// <summary>Optional clause text attached to the PDF before signing (UTF-8, sent base64).</summary>
    public string? Clause { get; init; }

    /// <summary>Clause file name, default zaradek.txt (sent base64).</summary>
    public string? ClauseName { get; init; }

    /// <summary>Clause mode: attachment (default) or annotation (for already signed PDFs).</summary>
    public string? ClauseMode { get; init; }

    /// <summary>The client's own user, recorded in the audit.</summary>
    public string? OnBehalfOf { get; init; }

    /// <summary>TSA profile of an extension (Tsa-Profile); null for the default. Signatures use their key's profile.</summary>
    public string? TsaProfile { get; init; }
}

/// <summary>Options of a validation.</summary>
public sealed class ValidateOptions
{
    /// <summary>Validate as of this time instead of now.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>No OCSP, CRL or AIA requests: only the data in the document.</summary>
    public bool Offline { get; init; }
}

/// <summary>A DSS XML report returned by the validation endpoint.</summary>
public sealed record ValidationReport(string ContentType, string Body);

/// <summary>A non-success answer of the service.</summary>
public sealed class SignServiceException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
