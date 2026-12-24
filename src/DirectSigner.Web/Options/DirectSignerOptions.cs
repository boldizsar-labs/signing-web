namespace DirectSigner.Web.Options;

public sealed class SignServiceOptions
{
    public const string SectionName = "SignService";
    public string Url { get; set; } = "http://localhost:8097/";
    public string ApiKey { get; set; } = string.Empty;
    public int HttpTimeoutSeconds { get; set; } = 90;
    public string? TrustCertificatePath { get; set; }
}

public sealed class StorageOptions
{
    public const string SectionName = "Storage";
    public string RootPath { get; set; } = "data/storage";
    public int MaxFileSizeMb { get; set; } = 50;
    public int MaxFilesPerSession { get; set; } = 20;
}

public sealed class SeedAdminOptions
{
    public const string SectionName = "SeedAdmin";
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FullName { get; set; } = "Rendszergazda";
}
