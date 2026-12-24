using System.Globalization;
using System.Security.Claims;
using DirectSigner.Web.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Services;

public static class DraftAndSessionEndpoints
{
    public static IEndpointRouteBuilder MapDirectSignerApis(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").RequireAuthorization();

        group.MapPost("/drafts/{sessionId:guid}/files", UploadDraftFileAsync)
            .DisableAntiforgery(); // Validated in the handler: the token comes in a header, and the body limit is raised there.

        group.MapDelete("/drafts/{sessionId:guid}/files/{documentId:guid}", DeleteDraftFileAsync);
        group.MapDelete("/drafts/{sessionId:guid}", ClearDraftAsync);

        group.MapGet("/sessions/{sessionId:guid}/status", GetSessionStatusAsync);
        group.MapPost("/sessions/{sessionId:guid}/renew-token/{submissionId:guid}", RenewTokenAsync);
        group.MapPost("/sessions/{sessionId:guid}/cancel", CancelSessionAsync);

        group.MapGet("/sessions/{sessionId:guid}/download/{documentId:guid}", DownloadDocumentAsync);
        group.MapGet("/sessions/{sessionId:guid}/zip", DownloadZipAsync);

        return app;
    }

    private static Guid GetUserId(ClaimsPrincipal principal) =>
        Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private static string? Translate(IStringLocalizer localizer, string? message) =>
        string.IsNullOrEmpty(message) ? message : localizer[message].Value;

    /// <summary>The same 400 answer for a missing or stale antiforgery token on every endpoint; null if valid.</summary>
    private static async Task<IResult?> ValidateAntiforgeryAsync(
        HttpContext httpContext, IAntiforgery antiforgery, IStringLocalizer localizer)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
            return null;
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest(new { error = localizer["Érvénytelen biztonsági token. Frissítse az oldalt."].Value });
        }
    }

    private static async Task<IResult> UploadDraftFileAsync(
        Guid sessionId,
        HttpContext httpContext,
        IAntiforgery antiforgery,
        AppDbContext db,
        FileStorageService storage,
        IStringLocalizer<SharedResource> localizer,
        CancellationToken ct)
    {
        if (await ValidateAntiforgeryAsync(httpContext, antiforgery, localizer) is { } invalid)
        {
            return invalid;
        }

        var maxBodyFeature = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (maxBodyFeature is { IsReadOnly: false })
        {
            maxBodyFeature.MaxRequestBodySize = storage.MaxFileSizeBytes + (1024 * 1024);
        }

        if (!httpContext.Request.HasFormContentType)
        {
            return Results.BadRequest(new { error = localizer["Multipart form kérés szükséges."].Value });
        }

        var form = await httpContext.Request.ReadFormAsync(ct);
        var file = form.Files.FirstOrDefault();
        if (file is null)
        {
            return Results.BadRequest(new { error = localizer["Nem érkezett fájl."].Value });
        }

        Guid userId = GetUserId(httpContext.User);
        var session = await db.SigningSessions
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId
                && s.Status == SessionStatus.Draft && s.Operation == SessionOperation.Sign && !s.IsDeleted, ct);

        if (session is null)
        {
            return Results.NotFound(new { error = localizer["A piszkozat menet nem található."].Value });
        }

        if (session.Documents.Count >= storage.MaxFilesPerSession)
        {
            return Results.BadRequest(new
            {
                error = localizer["Egy menetben legfeljebb {0} fájl tölthető fel.", storage.MaxFilesPerSession].Value
            });
        }

        // Names are unique in a draft: a shared ASiC-E container cannot hold two files of the same name.
        string safeName = FileStorageService.SanitizeFileName(file.FileName);
        if (session.Documents.Any(d => string.Equals(d.OriginalFileName, safeName, StringComparison.OrdinalIgnoreCase)))
        {
            return Results.BadRequest(new { error = localizer["Ilyen nevű fájl már szerepel a listában: {0}", safeName].Value });
        }

        var docId = Guid.NewGuid();
        try
        {
            await using var stream = file.OpenReadStream();
            var stored = await storage.SaveDraftFileAsync(session.Id, docId, file.FileName, stream, ct);

            var doc = new SessionDocument
            {
                Id = docId,
                SessionId = session.Id,
                OriginalFileName = stored.SafeFileName,
                IsPdf = stored.IsPdf,
                FileSizeBytes = stored.SizeBytes,
                InputSha256 = stored.Sha256Hex,
                StoredInputPath = stored.StoredPath,
                Status = DocumentStatus.Draft,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.SessionDocuments.Add(doc);
            await db.SaveChangesAsync(ct);

            return Results.Ok(new
            {
                id = doc.Id,
                fileName = doc.OriginalFileName,
                isPdf = doc.IsPdf,
                sizeBytes = doc.FileSizeBytes
            });
        }
        catch (UserErrorException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> DeleteDraftFileAsync(
        Guid sessionId,
        Guid documentId,
        HttpContext httpContext,
        IAntiforgery antiforgery,
        AppDbContext db,
        FileStorageService storage,
        IStringLocalizer<SharedResource> localizer,
        CancellationToken ct)
    {
        if (await ValidateAntiforgeryAsync(httpContext, antiforgery, localizer) is { } invalid)
        {
            return invalid;
        }
        Guid userId = GetUserId(httpContext.User);

        var doc = await db.SessionDocuments
            .Include(d => d.Session)
            .FirstOrDefaultAsync(d =>
                d.Id == documentId &&
                d.SessionId == sessionId &&
                d.Session!.UserId == userId &&
                d.Session.Status == SessionStatus.Draft &&
                d.Session.Operation == SessionOperation.Sign &&
                !d.Session.IsDeleted, ct);

        if (doc is null)
        {
            return Results.NotFound();
        }

        storage.TryDeleteFile(doc.StoredInputPath);
        db.SessionDocuments.Remove(doc);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { deleted = true });
    }

    private static async Task<IResult> ClearDraftAsync(
        Guid sessionId,
        HttpContext httpContext,
        IAntiforgery antiforgery,
        AppDbContext db,
        FileStorageService storage,
        IStringLocalizer<SharedResource> localizer,
        CancellationToken ct)
    {
        if (await ValidateAntiforgeryAsync(httpContext, antiforgery, localizer) is { } invalid)
        {
            return invalid;
        }
        Guid userId = GetUserId(httpContext.User);

        var session = await db.SigningSessions
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId
                && s.Status == SessionStatus.Draft && s.Operation == SessionOperation.Sign && !s.IsDeleted, ct);

        if (session is null)
        {
            return Results.NotFound();
        }

        storage.DeleteSessionFiles(session);
        db.SessionDocuments.RemoveRange(session.Documents);
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { cleared = true });
    }

    private static async Task<IResult> GetSessionStatusAsync(
        Guid sessionId,
        int? wait,
        HttpContext httpContext,
        SigningOrchestrator orchestrator,
        ApprovalTokenCache tokenCache,
        IStringLocalizer<SharedResource> localizer,
        CancellationToken ct)
    {
        Guid userId = GetUserId(httpContext.User);
        int waitSec = Math.Clamp(wait ?? 0, 0, 30);

        SigningSession session;
        try
        {
            session = await orchestrator.RefreshSessionAsync(sessionId, userId, waitSec, isBackgroundPoll: false, ct);
        }
        catch (UserErrorException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }

        var orderedSubs = session.Submissions.OrderBy(s => s.SequenceOrder).ToList();
        var activeApproval = orderedSubs.FirstOrDefault(s => s.Status == SubmissionStatus.AwaitingApproval);
        string? launchUrl = null;
        if (activeApproval is not null && !string.IsNullOrWhiteSpace(activeApproval.ApprovalLink))
        {
            string? token = tokenCache.Get(userId, activeApproval.Id);
            if (!string.IsNullOrWhiteSpace(token))
            {
                launchUrl = activeApproval.ApprovalLink + "&token=" + Uri.EscapeDataString(token)
                    + "&lang=" + CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            }
        }

        return Results.Ok(new
        {
            sessionId = session.Id,
            status = session.Status.ToString(),
            isTest = session.IsTestSession,
            isFinished = session.Status is SessionStatus.Completed or SessionStatus.PartiallyCompleted or SessionStatus.Failed or SessionStatus.Cancelled,
            isDelayed = session.Status == SessionStatus.DelayedQueued,
            totalSteps = orderedSubs.Count,
            currentStep = activeApproval?.SequenceOrder
                ?? orderedSubs.FirstOrDefault(s => s.Status is SubmissionStatus.Queued or SubmissionStatus.Running)?.SequenceOrder
                ?? orderedSubs.Count,
            activeSubmission = activeApproval is null ? null : new
            {
                id = activeApproval.Id,
                kind = activeApproval.Kind.ToString(),
                fileNames = activeApproval.Documents.Select(d => d.OriginalFileName).ToList(),
                launchUrl,
                hasToken = launchUrl is not null,
                expiresAt = activeApproval.ApprovalExpiresAt
            },
            // Stored messages are Hungarian when a background worker wrote them; the lookup translates those.
            errorMessage = Translate(localizer, orderedSubs.FirstOrDefault(s => s.Status == SubmissionStatus.Failed)?.ErrorMessage),
            documents = session.Documents.OrderBy(d => d.CreatedAt).Select(d => new
            {
                id = d.Id,
                name = d.OriginalFileName,
                status = d.Status.ToString(),
                error = Translate(localizer, d.ErrorMessage)
            }).ToList()
        });
    }

    private static async Task<IResult> RenewTokenAsync(
        Guid sessionId,
        Guid submissionId,
        HttpContext httpContext,
        IAntiforgery antiforgery,
        SigningOrchestrator orchestrator,
        IStringLocalizer<SharedResource> localizer,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        if (await ValidateAntiforgeryAsync(httpContext, antiforgery, localizer) is { } invalid)
        {
            return invalid;
        }
        Guid userId = GetUserId(httpContext.User);
        try
        {
            await orchestrator.RenewApprovalTokenAsync(sessionId, submissionId, userId, ct);
            return Results.Ok(new { renewed = true });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var logger = loggerFactory.CreateLogger(typeof(DraftAndSessionEndpoints));
            return Results.BadRequest(new { error = SigningErrorMapper.Describe(ex, localizer, logger) });
        }
    }

    private static async Task<IResult> CancelSessionAsync(
        Guid sessionId,
        HttpContext httpContext,
        IAntiforgery antiforgery,
        SigningOrchestrator orchestrator,
        IStringLocalizer<SharedResource> localizer,
        CancellationToken ct)
    {
        if (await ValidateAntiforgeryAsync(httpContext, antiforgery, localizer) is { } invalid)
        {
            return invalid;
        }
        Guid userId = GetUserId(httpContext.User);
        try
        {
            await orchestrator.CancelSessionAsync(sessionId, userId, httpContext.Connection.RemoteIpAddress?.ToString(), ct);
        }
        catch (UserErrorException ex)
        {
            return Results.NotFound(new { error = ex.Message });
        }
        return Results.Ok(new { cancelled = true });
    }

    private static async Task<IResult> DownloadDocumentAsync(
        Guid sessionId,
        Guid documentId,
        HttpContext httpContext,
        AppDbContext db,
        AuditService audit,
        IStringLocalizer<SharedResource> localizer,
        CancellationToken ct)
    {
        Guid userId = GetUserId(httpContext.User);
        var doc = await db.SessionDocuments
            .Include(d => d.Session)
            .FirstOrDefaultAsync(d =>
                d.Id == documentId &&
                d.SessionId == sessionId &&
                d.Session!.UserId == userId &&
                !d.Session.IsDeleted, ct);

        if (doc is null || doc.Status != DocumentStatus.Done || string.IsNullOrWhiteSpace(doc.StoredOutputPath) || !File.Exists(doc.StoredOutputPath))
        {
            return Results.NotFound(localizer["A fájl már nem érhető el vagy lejárt."].Value);
        }

        string downloadName = doc.OutputFileName ?? doc.OriginalFileName;
        string contentType = downloadName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? "application/pdf"
            : "application/vnd.etsi.asic-e+zip";

        await audit.LogAsync(
            AuditEvents.DocumentDownloaded,
            userId,
            httpContext.User.Identity?.Name,
            downloadName,
            doc.OutputSha256,
            httpContext.Connection.RemoteIpAddress?.ToString(),
            $"SessionId={sessionId}",
            ct);

        return Results.File(doc.StoredOutputPath, contentType, downloadName, enableRangeProcessing: true);
    }

    private static async Task DownloadZipAsync(
        Guid sessionId,
        HttpContext httpContext,
        AppDbContext db,
        FileStorageService storage,
        AuditService audit,
        CancellationToken ct)
    {
        Guid userId = GetUserId(httpContext.User);
        var session = await db.SigningSessions
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId && !s.IsDeleted, ct);

        if (session is null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var entries = SessionOutputHelper.BuildOutputEntries(session).Where(e => e.CanDownload).ToList();
        if (entries.Count == 0)
        {
            httpContext.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var bodyControl = httpContext.Features.Get<IHttpBodyControlFeature>();
        if (bodyControl is not null)
        {
            bodyControl.AllowSynchronousIO = true;
        }

        string zipName = $"direct_signer_{session.CreatedAt.LocalDateTime:yyyyMMdd_HHmm}.zip";
        httpContext.Response.ContentType = "application/zip";
        httpContext.Response.Headers.ContentDisposition = $"attachment; filename=\"{zipName}\"";

        var uniqueDocs = entries
            .Select(e => session.Documents.First(d => d.Id == e.RepresentativeDocumentId))
            .ToList();

        await storage.WriteZipAsync(uniqueDocs, httpContext.Response.Body, ct);

        await audit.LogAsync(
            AuditEvents.DocumentDownloaded,
            userId,
            httpContext.User.Identity?.Name,
            zipName,
            ipAddress: httpContext.Connection.RemoteIpAddress?.ToString(),
            details: $"SessionId={sessionId};Count={uniqueDocs.Count}",
            ct: ct);
    }
}
