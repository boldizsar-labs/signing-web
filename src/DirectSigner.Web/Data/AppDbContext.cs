using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace DirectSigner.Web.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<UserAllowedStamp> UserAllowedStamps => Set<UserAllowedStamp>();
    public DbSet<StampConfig> StampConfigs => Set<StampConfig>();
    public DbSet<SystemSettings> SystemSettings => Set<SystemSettings>();
    public DbSet<SigningSession> SigningSessions => Set<SigningSession>();
    public DbSet<ServiceSubmission> ServiceSubmissions => Set<ServiceSubmission>();
    public DbSet<SessionDocument> SessionDocuments => Set<SessionDocument>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(b =>
        {
            b.Property(u => u.FullName).HasMaxLength(120);
            b.Property(u => u.ExpectedSignerIdentifier).HasMaxLength(150);
        });

        builder.Entity<UserAllowedStamp>(b =>
        {
            b.HasKey(x => new { x.UserId, x.SigningKeyName });
            b.Property(x => x.SigningKeyName).HasMaxLength(100);
            b.HasOne(x => x.User)
                .WithMany(u => u.AllowedStamps)
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StampConfig>(b =>
        {
            b.HasKey(x => x.SigningKeyName);
            b.Property(x => x.SigningKeyName).HasMaxLength(100);
            b.Property(x => x.DisplayName).HasMaxLength(200);
        });

        builder.Entity<SystemSettings>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.DefaultSignatureLevel).HasMaxLength(16);
            b.Property(x => x.DefaultAppearanceTemplate).HasMaxLength(100);
            b.Property(x => x.LocalSignerDownloadUrl).HasMaxLength(500);
        });

        builder.Entity<SigningSession>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.SigningKeyName).HasMaxLength(100);
            b.Property(x => x.SigningDisplayName).HasMaxLength(200);
            b.Property(x => x.SignatureLevel).HasMaxLength(16);
            b.HasIndex(x => new { x.UserId, x.CreatedAt });
            b.HasIndex(x => new { x.Status, x.ExpiresAt });
            b.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ServiceSubmission>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.IdempotencyKey).HasMaxLength(80);
            b.Property(x => x.ApprovalLink).HasMaxLength(500);
            b.Property(x => x.ErrorMessage).HasMaxLength(1000);
            b.HasIndex(x => x.IdempotencyKey).IsUnique();
            b.HasOne(x => x.Session)
                .WithMany(s => s.Submissions)
                .HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<SessionDocument>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.OriginalFileName).HasMaxLength(255);
            b.Property(x => x.InputSha256).HasMaxLength(64);
            b.Property(x => x.StoredInputPath).HasMaxLength(500);
            b.Property(x => x.OutputFileName).HasMaxLength(255);
            b.Property(x => x.StoredOutputPath).HasMaxLength(500);
            b.Property(x => x.OutputSha256).HasMaxLength(64);
            b.Property(x => x.ErrorMessage).HasMaxLength(1000);
            b.HasOne(x => x.Session)
                .WithMany(s => s.Documents)
                .HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Submission)
                .WithMany(sub => sub.Documents)
                .HasForeignKey(x => x.SubmissionId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        builder.Entity<AuditLog>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.UserName).HasMaxLength(100);
            b.Property(x => x.EventType).HasMaxLength(60);
            b.Property(x => x.TargetInfo).HasMaxLength(300);
            b.Property(x => x.FileSha256).HasMaxLength(64);
            b.Property(x => x.IpAddress).HasMaxLength(64);
            b.Property(x => x.Details).HasMaxLength(2000);
            b.HasIndex(x => x.Timestamp);
            b.HasIndex(x => x.UserId);
        });
    }
}
