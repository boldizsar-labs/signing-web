using DirectSigner.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace DirectSigner.Web.Services;

/// <summary>
/// Periodically polls delayed/in-progress sessions (e.g., when TSA/OCSP was temporarily unavailable)
/// and downloads results so they become available in History.
/// </summary>
public sealed class DelayedSigningMonitorService(
    IServiceScopeFactory scopeFactory,
    ILogger<DelayedSigningMonitorService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var orchestrator = scope.ServiceProvider.GetRequiredService<SigningOrchestrator>();

                // AwaitingApproval too: an abandoned approval expires in the service, and only a poll brings the
                // session to its final state, which starts its retention period.
                var cutoff = DateTimeOffset.UtcNow.AddSeconds(-30);
                var pendingSessions = await db.SigningSessions
                    .Where(s => !s.IsDeleted &&
                                (s.Status == SessionStatus.DelayedQueued ||
                                 ((s.Status == SessionStatus.InProgress || s.Status == SessionStatus.AwaitingApproval)
                                  && s.StartedAt < cutoff)))
                    .Select(s => new { s.Id, s.UserId })
                    .ToListAsync(stoppingToken);

                foreach (var item in pendingSessions)
                {
                    await orchestrator.RefreshSessionAsync(item.Id, item.UserId, waitSeconds: 0, isBackgroundPoll: true, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Background polling of pending sessions failed");
            }
        }
    }
}

/// <summary>
/// Cleans up expired result files (after 24h) and abandoned draft uploads.
/// </summary>
public sealed class RetentionCleanupService(
    IServiceScopeFactory scopeFactory,
    ILogger<RetentionCleanupService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunCleanupOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Retention cleanup failed");
            }
        }
    }

    public const int StaleSessionDays = 7;

    public async Task<int> RunCleanupOnceAsync(CancellationToken ct = default)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<FileStorageService>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<SigningOrchestrator>();

        var now = DateTimeOffset.UtcNow;
        var draftCutoff = now.AddHours(-2);
        // Backstop for a session that never reached a final state (e.g. its jobs were lost in the service):
        // well past the service's 24 h waiting and approval limits.
        var staleCutoff = now.AddDays(-StaleSessionDays);

        var toPurge = await db.SigningSessions
            .Include(s => s.Documents)
            .Include(s => s.Submissions)
            .Where(s => !s.IsDeleted &&
                        ((s.ExpiresAt != null && s.ExpiresAt <= now) ||
                         (s.Status == SessionStatus.Draft && s.CreatedAt <= draftCutoff) ||
                         (s.ExpiresAt == null && s.CreatedAt <= staleCutoff)))
            .ToListAsync(ct);

        foreach (var session in toPurge)
        {
            foreach (var sub in session.Submissions)
            {
                await orchestrator.DeleteRemoteWithRetryAsync(sub, ct);
            }
            storage.DeleteSessionFiles(session);
            session.IsDeleted = true;
        }

        if (toPurge.Count > 0)
        {
            await db.SaveChangesAsync(ct);
        }

        return toPurge.Count;
    }
}
