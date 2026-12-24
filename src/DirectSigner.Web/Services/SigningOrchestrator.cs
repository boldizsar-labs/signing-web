using System.Text;
using DirectSigner.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using SignService.Client;

namespace DirectSigner.Web.Services;

public sealed class SigningOrchestrator(
    AppDbContext db,
    SignServiceClient signClient,
    KeyCatalogService keyCatalog,
    SettingsService settingsService,
    FileStorageService storage,
    ApprovalTokenCache tokenCache,
    AuditService audit,
    ILogger<SigningOrchestrator> logger,
    IStringLocalizer<SharedResource> localizer)
{
    // The sign-service accepts up to 64 KB in JSON, but upload requests carry the clause in HTTP headers,
    // which Tomcat limits (8 KB by default). 4 KB of UTF-8 stays safely below that after base64 expansion.
    private const int MaxClauseBytes = 4000;

    public async Task<SigningSession> GetOrCreateDraftSessionAsync(Guid userId, Guid? sessionId, CancellationToken ct = default)
    {
        if (sessionId.HasValue)
        {
            var existing = await db.SigningSessions
                .Include(s => s.Documents)
                .FirstOrDefaultAsync(s => s.Id == sessionId.Value && s.UserId == userId
                    && s.Status == SessionStatus.Draft && s.Operation == SessionOperation.Sign && !s.IsDeleted, ct);
            if (existing is not null)
            {
                return existing;
            }
        }

        var draft = new SigningSession
        {
            UserId = userId,
            Status = SessionStatus.Draft,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.SigningSessions.Add(draft);
        await db.SaveChangesAsync(ct);
        return draft;
    }

    public async Task StartSessionAsync(
        Guid sessionId,
        AppUser user,
        SigningMode mode,
        string? stampKeyName,
        string signatureLevel,
        bool visibleSignature,
        AsicGrouping asicGrouping,
        string? ipAddress,
        string? clauseText = null,
        string? clauseFileName = null,
        string? clauseMode = null,
        CancellationToken ct = default)
    {
        var session = await db.SigningSessions
            .Include(s => s.Documents)
            .Include(s => s.Submissions)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == user.Id && !s.IsDeleted, ct)
            ?? throw new UserErrorException(localizer["A hitelesítési menet nem található."]);

        if (session.Operation != SessionOperation.Sign)
        {
            throw new UserErrorException(localizer["Ez a menet nem aláírási művelet."]);
        }

        if (session.Status != SessionStatus.Draft)
        {
            throw new UserErrorException(localizer["Ez a menet már elindításra került."]);
        }

        if (session.Documents.Count == 0)
        {
            throw new UserErrorException(localizer["Legalább egy dokumentum feltöltése szükséges."]);
        }

        var settings = await settingsService.GetAsync(ct);
        var catalog = await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct);
        if (!catalog.ServiceReachable)
        {
            throw new UserErrorException(catalog.ErrorMessage ?? localizer["A hitelesítő szolgáltatás nem érhető el."]);
        }

        string resolvedKeyName;
        string? displayName;
        string? expectedSigner = null;

        if (mode == SigningMode.Personal)
        {
            if (!user.PersonalSigningEnabled || string.IsNullOrWhiteSpace(user.ExpectedSignerIdentifier))
            {
                throw new UserErrorException(localizer["A személyes aláírás nincs engedélyezve vagy hiányzik a várt aláíró azonosítója."]);
            }

            var personalKey = catalog.PersonalKeys.FirstOrDefault()
                ?? throw new UserErrorException(localizer["A hitelesítő szolgáltatásban nincs konfigurálva kliensoldali személyes kulcs."]);

            resolvedKeyName = personalKey.Name;
            displayName = null;
            expectedSigner = user.ExpectedSignerIdentifier.Trim();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(stampKeyName))
            {
                throw new UserErrorException(localizer["Válasszon elektronikus bélyegzőt."]);
            }

            bool isAllowed = await db.UserAllowedStamps
                .AnyAsync(x => x.UserId == user.Id && x.SigningKeyName == stampKeyName, ct);
            if (!isAllowed)
            {
                throw new UserErrorException(localizer["A kiválasztott bélyegző használata nincs engedélyezve az Ön számára."]);
            }

            var stamp = catalog.Stamps.FirstOrDefault(s => s.SigningKeyName == stampKeyName && !s.IsHidden)
                ?? throw new UserErrorException(localizer["A kiválasztott bélyegző nem elérhető."]);
            if (stamp.IsExpired)
            {
                throw new UserErrorException(localizer["A kiválasztott bélyegző tanúsítványa lejárt."]);
            }

            resolvedKeyName = stamp.SigningKeyName;
            displayName = stamp.DisplayName;
        }

        string? normalizedClause = string.IsNullOrWhiteSpace(clauseText) ? null : clauseText.Trim();
        if (normalizedClause is not null && !session.Documents.Any(d => d.IsPdf))
        {
            normalizedClause = null;
        }
        string? normalizedClauseName = null;
        string? normalizedClauseMode = null;
        if (normalizedClause is not null)
        {
            if (Encoding.UTF8.GetByteCount(normalizedClause) > MaxClauseBytes)
            {
                throw new UserErrorException(
                    localizer["A hitelesítési záradék legfeljebb {0} KB lehet.", MaxClauseBytes / 1000]);
            }
            normalizedClauseName = NormalizeClauseFileName(clauseFileName);
            // Same default as the sign-service: attachment, unless annotation is asked for.
            normalizedClauseMode = string.Equals(clauseMode, "annotation", StringComparison.OrdinalIgnoreCase)
                ? "annotation"
                : "attachment";
        }

        session.Mode = mode;
        session.SigningKeyName = resolvedKeyName;
        session.SigningDisplayName = displayName;
        session.SignatureLevel = SettingsService.NormalizeLevel(signatureLevel);
        session.VisibleSignature = visibleSignature;
        session.AsicGrouping = asicGrouping;
        session.ClauseText = normalizedClause;
        session.ClauseFileName = normalizedClauseName;
        session.ClauseMode = normalizedClauseMode;
        session.StartedAt = DateTimeOffset.UtcNow;

        BuildSubmissionsForSession(session);
        // The submissions' idempotency keys are unique: a second, concurrent start of the same draft fails here.
        await db.SaveChangesAsync(ct);

        // Seal: every submission at once. Personal: one approval at a time, the next after the previous is done.
        var ordered = session.Submissions.OrderBy(x => x.SequenceOrder).ToList();
        try
        {
            foreach (var sub in mode == SigningMode.Seal ? ordered : ordered.Take(1))
            {
                await DispatchSubmissionAsync(session, sub, user, expectedSigner, settings, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await FailUndispatchedAsync(session, ex, settings, ct);
            throw;
        }
        session.Status = ordered.Any(s => s.Status == SubmissionStatus.AwaitingApproval)
            ? SessionStatus.AwaitingApproval
            : SessionStatus.InProgress;

        await db.SaveChangesAsync(ct);
        await audit.LogAsync(
            AuditEvents.SigningStarted,
            user.Id,
            user.UserName,
            $"{mode} | {displayName ?? resolvedKeyName} | {session.SignatureLevel} | {session.Documents.Count} file(s)",
            session.Documents.FirstOrDefault()?.InputSha256,
            ipAddress,
            $"SessionId={session.Id}",
            ct);
    }

    public async Task<SigningSession> StartTestSigningAsync(AppUser user, string? ipAddress, CancellationToken ct = default)
    {
        if (!user.PersonalSigningEnabled || string.IsNullOrWhiteSpace(user.ExpectedSignerIdentifier))
        {
            throw new UserErrorException(localizer["A személyes aláírás nincs engedélyezve az Ön fiókjához."]);
        }

        var settings = await settingsService.GetAsync(ct);
        var catalog = await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct);
        if (!catalog.ServiceReachable)
        {
            throw new UserErrorException(catalog.ErrorMessage ?? localizer["A hitelesítő szolgáltatás nem érhető el."]);
        }

        var personalKey = catalog.PersonalKeys.FirstOrDefault()
            ?? throw new UserErrorException(localizer["Nincs konfigurálva személyes aláíró kulcs a hitelesítő szolgáltatásban."]);

        var session = new SigningSession
        {
            UserId = user.Id,
            Mode = SigningMode.Personal,
            SigningKeyName = personalKey.Name,
            SignatureLevel = settings.DefaultSignatureLevel,
            VisibleSignature = false,
            AsicGrouping = AsicGrouping.SingleContainer,
            Status = SessionStatus.Draft,
            IsTestSession = true,
            CreatedAt = DateTimeOffset.UtcNow,
            StartedAt = DateTimeOffset.UtcNow
        };

        var docId = Guid.NewGuid();
        byte[] pdfBytes = FileStorageService.GenerateMinimalTestPdf($"Direct Signer Proba - {DateTimeOffset.Now:yyyy-MM-dd HH:mm}");
        await using var ms = new MemoryStream(pdfBytes);
        var stored = await storage.SaveDraftFileAsync(session.Id, docId, "proba_dokumentum.pdf", ms, ct);

        session.Documents.Add(new SessionDocument
        {
            Id = docId,
            SessionId = session.Id,
            OriginalFileName = stored.SafeFileName,
            IsPdf = true,
            FileSizeBytes = stored.SizeBytes,
            InputSha256 = stored.Sha256Hex,
            StoredInputPath = stored.StoredPath,
            Status = DocumentStatus.Draft
        });

        db.SigningSessions.Add(session);
        BuildSubmissionsForSession(session);
        await db.SaveChangesAsync(ct);

        var sub = session.Submissions.First();
        await DispatchSubmissionAsync(session, sub, user, user.ExpectedSignerIdentifier.Trim(), settings, ct);
        session.Status = sub.Status == SubmissionStatus.AwaitingApproval
            ? SessionStatus.AwaitingApproval
            : SessionStatus.InProgress;
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditEvents.SigningStarted, user.Id, user.UserName, "Personal signature test", stored.Sha256Hex, ipAddress, $"SessionId={session.Id}", ct);
        return session;
    }

    public async Task<SigningSession> CreateExtensionDraftAsync(
        AppUser user,
        string originalFileName,
        Stream source,
        CancellationToken ct = default)
    {
        var session = new SigningSession
        {
            UserId = user.Id,
            Mode = SigningMode.Seal,
            Operation = SessionOperation.Extend,
            SigningKeyName = string.Empty,
            SignatureLevel = "b-lta",
            VisibleSignature = false,
            AsicGrouping = AsicGrouping.SingleContainer,
            Status = SessionStatus.Draft,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.SigningSessions.Add(session);
        await db.SaveChangesAsync(ct);

        Guid docId = Guid.NewGuid();
        StoredDraftFile stored;
        try
        {
            stored = await storage.SaveDraftFileAsync(session.Id, docId, originalFileName, source, ct);
        }
        catch
        {
            db.SigningSessions.Remove(session);
            await db.SaveChangesAsync(ct);
            throw;
        }

        var doc = new SessionDocument
        {
            Id = docId,
            SessionId = session.Id,
            OriginalFileName = stored.SafeFileName,
            IsPdf = stored.IsPdf,
            FileSizeBytes = stored.SizeBytes,
            InputSha256 = stored.Sha256Hex,
            StoredInputPath = stored.StoredPath,
            Status = DocumentStatus.Draft
        };
        session.Documents.Add(doc);

        if (!stored.IsPdf)
        {
            storage.DeleteSessionFiles(session);
            db.SigningSessions.Remove(session);
            await db.SaveChangesAsync(ct);
            throw new UserErrorException(localizer["A kiterjesztéshez érvényes PDF szükséges."]);
        }

        await db.SaveChangesAsync(ct);
        return session;
    }

    public async Task StartExtensionAsync(
        Guid sessionId,
        AppUser user,
        string targetLevel,
        string? tsaProfile,
        string? ipAddress,
        CancellationToken ct = default)
    {
        var session = await db.SigningSessions
            .Include(s => s.Documents)
            .Include(s => s.Submissions)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == user.Id && !s.IsDeleted, ct)
            ?? throw new UserErrorException(localizer["A kiterjesztési menet nem található."]);

        if (session.Operation != SessionOperation.Extend)
        {
            throw new UserErrorException(localizer["Ez a menet nem kiterjesztési művelet."]);
        }
        if (session.Status != SessionStatus.Draft)
        {
            throw new UserErrorException(localizer["Ez a kiterjesztés már elindításra került."]);
        }
        if (session.Documents.Count != 1)
        {
            throw new UserErrorException(localizer["A kiterjesztéshez pontosan egy PDF szükséges."]);
        }

        var doc = session.Documents[0];
        if (!doc.IsPdf || string.IsNullOrWhiteSpace(doc.StoredInputPath) || !File.Exists(doc.StoredInputPath))
        {
            throw new UserErrorException(localizer["A kiterjesztendő PDF nem található."]);
        }

        string normalizedLevel = NormalizeExtensionLevel(targetLevel);
        var settings = await settingsService.GetAsync(ct);
        session.SignatureLevel = normalizedLevel;
        session.TsaProfile = string.IsNullOrWhiteSpace(tsaProfile) ? null : tsaProfile;
        session.StartedAt = DateTimeOffset.UtcNow;
        BuildSubmissionsForSession(session);
        await db.SaveChangesAsync(ct);

        var sub = session.Submissions.OrderBy(s => s.SequenceOrder).First();
        try
        {
            await DispatchSubmissionAsync(session, sub, user, expectedSigner: null, settings, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            await FailUndispatchedAsync(session, ex, settings, ct);
            throw;
        }

        session.Status = SessionStatus.InProgress;
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(
            AuditEvents.ExtensionStarted,
            user.Id,
            user.UserName,
            session.TsaProfile is null
                ? $"Extension | {normalizedLevel} | {doc.OriginalFileName}"
                : $"Extension | {normalizedLevel} | TSA: {session.TsaProfile} | {doc.OriginalFileName}",
            doc.InputSha256,
            ipAddress,
            $"SessionId={session.Id}",
            ct);
    }

    private void BuildSubmissionsForSession(SigningSession session)
    {
        if (session.Operation == SessionOperation.Extend)
        {
            var doc = session.Documents.SingleOrDefault()
                ?? throw new UserErrorException(localizer["A kiterjesztéshez pontosan egy PDF szükséges."]);
            var extSub = new ServiceSubmission
            {
                SessionId = session.Id,
                SequenceOrder = 1,
                IdempotencyKey = $"{session.Id:N}-1",
                Kind = SubmissionKind.PadesExtend,
                Status = SubmissionStatus.Pending
            };
            doc.Submission = extSub;
            doc.SubmissionId = extSub.Id;
            doc.Status = DocumentStatus.Pending;
            doc.OutputFileName = storage.BuildExtendedFileName(doc.OriginalFileName);
            extSub.Documents.Add(doc);
            session.Submissions.Add(extSub);
            return;
        }

        int seq = 1;
        var pdfs = session.Documents.Where(d => d.IsPdf).ToList();
        var nonPdfs = session.Documents.Where(d => !d.IsPdf).ToList();

        if (pdfs.Count > 0)
        {
            var pdfSub = new ServiceSubmission
            {
                SessionId = session.Id,
                SequenceOrder = seq,
                IdempotencyKey = $"{session.Id:N}-{seq}",
                Kind = SubmissionKind.PadesBatch,
                Status = SubmissionStatus.Pending
            };
            seq++;
            foreach (var doc in pdfs)
            {
                doc.Submission = pdfSub;
                doc.SubmissionId = pdfSub.Id;
                doc.Status = DocumentStatus.Pending;
                doc.OutputFileName = storage.BuildOutputFileName(doc.OriginalFileName, isPdf: true);
                pdfSub.Documents.Add(doc);
            }
            session.Submissions.Add(pdfSub);
        }

        if (nonPdfs.Count > 0)
        {
            if (nonPdfs.Count == 1 || session.AsicGrouping == AsicGrouping.SingleContainer)
            {
                var asicSub = new ServiceSubmission
                {
                    SessionId = session.Id,
                    SequenceOrder = seq,
                    IdempotencyKey = $"{session.Id:N}-{seq}",
                    Kind = SubmissionKind.AsicJob,
                    Status = SubmissionStatus.Pending
                };
                string outputName = nonPdfs.Count == 1
                    ? storage.BuildOutputFileName(nonPdfs[0].OriginalFileName, isPdf: false)
                    : storage.BuildOutputFileName("dokumentumok", isPdf: false, sequenceOrder: seq, isCommonAsic: true);
                seq++;
                foreach (var doc in nonPdfs)
                {
                    doc.Submission = asicSub;
                    doc.SubmissionId = asicSub.Id;
                    doc.Status = DocumentStatus.Pending;
                    doc.OutputFileName = outputName;
                    asicSub.Documents.Add(doc);
                }
                session.Submissions.Add(asicSub);
            }
            else
            {
                foreach (var doc in nonPdfs)
                {
                    var asicSub = new ServiceSubmission
                    {
                        SessionId = session.Id,
                        SequenceOrder = seq,
                        IdempotencyKey = $"{session.Id:N}-{seq}",
                        Kind = SubmissionKind.AsicJob,
                        Status = SubmissionStatus.Pending
                    };
                    seq++;
                    doc.Submission = asicSub;
                    doc.SubmissionId = asicSub.Id;
                    doc.Status = DocumentStatus.Pending;
                    doc.OutputFileName = storage.BuildOutputFileName(doc.OriginalFileName, isPdf: false);
                    asicSub.Documents.Add(doc);
                    session.Submissions.Add(asicSub);
                }
            }
        }
    }

    private async Task DispatchSubmissionAsync(
        SigningSession session,
        ServiceSubmission sub,
        AppUser user,
        string? expectedSigner,
        SystemSettings settings,
        CancellationToken ct)
    {
        string? appearance = session.VisibleSignature
            ? (string.IsNullOrWhiteSpace(settings.DefaultAppearanceTemplate) ? null : settings.DefaultAppearanceTemplate)
            : "none";

        var signOptions = new SignOptions
        {
            SigningKey = session.SigningKeyName,
            Appearance = sub.Kind == SubmissionKind.PadesBatch ? appearance : null,
            ExpectedSigner = expectedSigner,
            Clause = sub.Kind == SubmissionKind.PadesBatch ? session.ClauseText : null,
            ClauseName = sub.Kind == SubmissionKind.PadesBatch ? session.ClauseFileName : null,
            ClauseMode = sub.Kind == SubmissionKind.PadesBatch ? session.ClauseMode : null,
            OnBehalfOf = string.IsNullOrWhiteSpace(user.FullName) ? user.UserName : $"{user.FullName} ({user.UserName})",
            TsaProfile = sub.Kind == SubmissionKind.PadesExtend ? session.TsaProfile : null
        };

        var openedStreams = new List<FileStream>();
        try
        {
            var uploadFiles = new List<UploadFile>();
            foreach (var doc in sub.Documents)
            {
                if (string.IsNullOrWhiteSpace(doc.StoredInputPath) || !File.Exists(doc.StoredInputPath))
                {
                    throw new UserErrorException(localizer["A feltöltött fájl nem található: {0}", doc.OriginalFileName]);
                }
                var fs = new FileStream(doc.StoredInputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                openedStreams.Add(fs);
                uploadFiles.Add(new UploadFile(doc.OriginalFileName, fs));
            }

            if (sub.Kind == SubmissionKind.PadesBatch)
            {
                Batch batch = await signClient.SubmitPdfBatchAsync(uploadFiles, session.SignatureLevel, sub.IdempotencyKey, signOptions, ct);
                sub.RemoteBatchId = batch.Id;
                sub.ApprovalLink = batch.Approval?.Link;
                sub.ApprovalExpiresAt = batch.Approval?.ExpiresAt;
                if (batch.Approval?.Token is { } token)
                {
                    tokenCache.Set(user.Id, sub.Id, token);
                }

                // The service returns the jobs in upload order (batch_index); uploadFiles follows sub.Documents.
                if (batch.Jobs.Count != sub.Documents.Count)
                {
                    throw new InvalidOperationException(
                        $"Batch {batch.Id} has {batch.Jobs.Count} jobs for {sub.Documents.Count} documents");
                }
                for (int i = 0; i < sub.Documents.Count; i++)
                {
                    var doc = sub.Documents[i];
                    var job = batch.Jobs[i];
                    doc.RemoteJobId = job.Id;
                    doc.Status = MapJobStatus(job.Status);
                    if (job.Status == JobStatus.Done && string.IsNullOrWhiteSpace(doc.StoredOutputPath))
                    {
                        await DownloadAndStoreJobResultAsync(session, doc, job.Id, ct);
                    }
                }

                sub.Status = batch.Approval is not null
                    ? SubmissionStatus.AwaitingApproval
                    : (batch.IsFinished ? DeriveBatchSubmissionStatus(batch) : SubmissionStatus.Queued);
            }
            else if (sub.Kind == SubmissionKind.PadesExtend)
            {
                UploadFile pdf = uploadFiles.Single();
                Job job = await signClient.SubmitPdfExtendAsync(
                    pdf.Content, session.SignatureLevel, sub.IdempotencyKey, signOptions, ct);

                sub.RemoteJobId = job.Id;
                foreach (var doc in sub.Documents)
                {
                    doc.RemoteJobId = job.Id;
                    doc.Status = MapJobStatus(job.Status);
                }

                if (job.Status == JobStatus.Done)
                {
                    await StoreSingleJobResultAsync(session, sub, job.Id, ct);
                }

                sub.Status = ToSubmissionStatus(job.Status);
            }
            else
            {
                Job job = await signClient.SubmitAsicEAsync(uploadFiles, session.SignatureLevel, sub.IdempotencyKey, signOptions, ct: ct);
                sub.RemoteJobId = job.Id;
                sub.ApprovalLink = job.Approval?.Link;
                sub.ApprovalExpiresAt = job.Approval?.ExpiresAt;
                if (job.Approval?.Token is { } token)
                {
                    tokenCache.Set(user.Id, sub.Id, token);
                }

                foreach (var doc in sub.Documents)
                {
                    doc.RemoteJobId = job.Id;
                    doc.Status = MapJobStatus(job.Status);
                }

                if (job.Status == JobStatus.Done)
                {
                    await StoreSingleJobResultAsync(session, sub, job.Id, ct);
                }

                sub.Status = ToSubmissionStatus(job.Status);
            }

            sub.UpdatedAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            foreach (var fs in openedStreams)
            {
                await fs.DisposeAsync();
            }
        }
    }

    public async Task<SigningSession> RefreshSessionAsync(
        Guid sessionId,
        Guid userId,
        int waitSeconds = 0,
        bool isBackgroundPoll = false,
        CancellationToken ct = default)
    {
        var session = await db.SigningSessions
            .Include(s => s.User)
            .Include(s => s.Submissions)
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId && !s.IsDeleted, ct)
            ?? throw new UserErrorException(localizer["A hitelesítési menet nem található."]);

        if (session.Status is SessionStatus.Draft or SessionStatus.Completed or SessionStatus.PartiallyCompleted or SessionStatus.Failed or SessionStatus.Cancelled)
        {
            return session;
        }

        var settings = await settingsService.GetAsync(ct);

        var activeSubmissions = session.Submissions
            .Where(s => s.Status is SubmissionStatus.Queued or SubmissionStatus.Running or SubmissionStatus.AwaitingApproval)
            .OrderBy(s => s.SequenceOrder)
            .ToList();

        bool allowWait = waitSeconds > 0 && activeSubmissions.Count == 1;
        foreach (var sub in activeSubmissions)
        {
            await SyncSubmissionAsync(session, sub, settings, allowWait ? waitSeconds : 0, ct);
        }

        // For personal signing, if no submission is currently awaiting approval or running,
        // dispatch the next Pending submission automatically when previous ones have completed/been approved.
        if (session.Mode == SigningMode.Personal &&
            !session.Submissions.Any(s => s.Status is SubmissionStatus.AwaitingApproval or SubmissionStatus.Running))
        {
            bool previousFailed = session.Submissions.Any(s => s.Status is SubmissionStatus.Failed or SubmissionStatus.Cancelled);
            var nextPending = session.Submissions
                .Where(s => s.Status == SubmissionStatus.Pending)
                .OrderBy(s => s.SequenceOrder)
                .FirstOrDefault();

            if (nextPending is not null && previousFailed)
            {
                // A failed or rejected step ends the run: the remaining steps would wait forever otherwise.
                string message = localizer["Nem indult el, mert egy korábbi lépés sikertelen volt."];
                foreach (var pending in session.Submissions.Where(s => s.Status == SubmissionStatus.Pending))
                {
                    FailSubmission(pending, message);
                }
            }
            else if (nextPending is not null && session.User is not null)
            {
                await DispatchSubmissionAsync(session, nextPending, session.User, session.User.ExpectedSignerIdentifier, settings, ct);
            }
        }

        UpdateAggregateSessionStatus(session, settings, isBackgroundPoll);
        await db.SaveChangesAsync(ct);

        if (session.IsTestSession && session.Status is SessionStatus.Completed or SessionStatus.Failed or SessionStatus.Cancelled)
        {
            await CleanupTestSessionAsync(session, ct);
        }

        return session;
    }

    private async Task SyncSubmissionAsync(
        SigningSession session,
        ServiceSubmission sub,
        SystemSettings settings,
        int waitSeconds,
        CancellationToken ct)
    {
        if (sub.Kind == SubmissionKind.PadesBatch && sub.RemoteBatchId is { } batchId)
        {
            Batch? batch = await signClient.GetBatchAsync(batchId, waitSeconds, ct);
            if (batch is null)
            {
                FailSubmission(sub, localizer["A köteg nem található a hitelesítő szolgáltatásban."]);
                return;
            }

            foreach (var job in batch.Jobs)
            {
                var doc = sub.Documents.FirstOrDefault(d => d.RemoteJobId == job.Id);
                if (doc is null)
                {
                    continue;
                }

                doc.Status = MapJobStatus(job.Status);
                if (job.Status == JobStatus.Failed)
                {
                    var (_, message) = SigningErrorMapper.Map(job.Error, localizer);
                    doc.ErrorMessage = message;
                }
                else if (job.Status == JobStatus.Done && string.IsNullOrWhiteSpace(doc.StoredOutputPath))
                {
                    await DownloadAndStoreJobResultAsync(session, doc, job.Id, ct);
                }
            }

            sub.Status = DeriveBatchSubmissionStatus(batch);
            if (sub.Status != SubmissionStatus.AwaitingApproval)
            {
                tokenCache.Remove(session.UserId, sub.Id);
            }
            if (sub.Status == SubmissionStatus.Failed)
            {
                sub.ErrorMessage = sub.Documents.FirstOrDefault(d => !string.IsNullOrWhiteSpace(d.ErrorMessage))?.ErrorMessage
                    ?? localizer["A köteg hitelesítése sikertelen."];
            }
            sub.UpdatedAt = DateTimeOffset.UtcNow;
        }
        else if ((sub.Kind == SubmissionKind.AsicJob || sub.Kind == SubmissionKind.PadesExtend)
                 && sub.RemoteJobId is { } jobId)
        {
            JobStatus known = sub.Status switch
            {
                SubmissionStatus.AwaitingApproval => JobStatus.AwaitingApproval,
                SubmissionStatus.Running => JobStatus.Running,
                _ => JobStatus.Queued
            };

            Job? job = await signClient.GetJobAsync(jobId, waitSeconds, known, ct);
            if (job is null)
            {
                FailSubmission(sub, localizer["A feladat nem található a hitelesítő szolgáltatásban."]);
                return;
            }

            if (job.Status == JobStatus.Done)
            {
                await StoreSingleJobResultAsync(session, sub, job.Id, ct);
                sub.Status = SubmissionStatus.Done;
                tokenCache.Remove(session.UserId, sub.Id);
            }
            else if (job.Status == JobStatus.Failed)
            {
                var (_, message) = SigningErrorMapper.Map(job.Error, localizer);
                FailSubmission(sub, message);
                tokenCache.Remove(session.UserId, sub.Id);
            }
            else if (job.Status == JobStatus.AwaitingApproval)
            {
                sub.Status = SubmissionStatus.AwaitingApproval;
                foreach (var d in sub.Documents)
                {
                    d.Status = DocumentStatus.Pending;
                }
            }
            else
            {
                sub.Status = job.Status == JobStatus.Running ? SubmissionStatus.Running : SubmissionStatus.Queued;
                tokenCache.Remove(session.UserId, sub.Id);
                foreach (var d in sub.Documents)
                {
                    d.Status = MapJobStatus(job.Status);
                }
            }
            sub.UpdatedAt = DateTimeOffset.UtcNow;
        }
    }

    private async Task DownloadAndStoreJobResultAsync(SigningSession session, SessionDocument doc, Guid remoteJobId, CancellationToken ct)
    {
        if (session.IsTestSession)
        {
            doc.Status = DocumentStatus.Done;
            storage.TryDeleteFile(doc.StoredInputPath);
            return;
        }

        string outName = doc.OutputFileName ?? storage.BuildOutputFileName(doc.OriginalFileName, doc.IsPdf);
        string outPath = storage.GetOutputFilePath(session.Id, doc.Id, outName);

        await using (var fs = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await signClient.DownloadResultAsync(remoteJobId, fs, ct);
        }

        doc.OutputFileName = outName;
        doc.StoredOutputPath = outPath;
        doc.OutputSha256 = await FileStorageService.ComputeSha256Async(outPath, ct);
        doc.Status = DocumentStatus.Done;
        storage.TryDeleteFile(doc.StoredInputPath);

        string completedEvent = session.Operation == SessionOperation.Extend
            ? AuditEvents.ExtensionCompleted
            : AuditEvents.SigningCompleted;

        await audit.LogAsync(
            completedEvent,
            session.UserId,
            session.User?.UserName,
            $"{outName} | {session.SigningDisplayName ?? session.Mode.ToString()}",
            doc.OutputSha256,
            details: $"SessionId={session.Id};JobId={remoteJobId}",
            ct: ct);
    }

    private void UpdateAggregateSessionStatus(SigningSession session, SystemSettings settings, bool isBackgroundPoll)
    {
        if (session.Submissions.Any(s => s.Status == SubmissionStatus.AwaitingApproval))
        {
            session.Status = SessionStatus.AwaitingApproval;
            return;
        }

        if (session.Submissions.Any(s => s.Status is SubmissionStatus.Queued or SubmissionStatus.Running or SubmissionStatus.Pending))
        {
            bool hasQueuedPostApproval = session.Submissions.Any(s =>
                s.Status == SubmissionStatus.Queued &&
                !string.IsNullOrWhiteSpace(s.ApprovalLink) &&
                (DateTimeOffset.UtcNow - s.UpdatedAt) > TimeSpan.FromSeconds(5));

            session.Status = (hasQueuedPostApproval || isBackgroundPoll)
                ? SessionStatus.DelayedQueued
                : SessionStatus.InProgress;
            return;
        }

        int doneCount = session.Documents.Count(d => d.Status == DocumentStatus.Done);
        int failCount = session.Documents.Count(d => d.Status == DocumentStatus.Failed);

        session.CompletedAt ??= DateTimeOffset.UtcNow;
        session.ExpiresAt ??= session.CompletedAt.Value.AddHours(settings.RetentionHours);

        if (doneCount > 0 && failCount == 0)
        {
            session.Status = SessionStatus.Completed;
        }
        else if (doneCount > 0 && failCount > 0)
        {
            session.Status = SessionStatus.PartiallyCompleted;
        }
        else
        {
            session.Status = SessionStatus.Failed;
        }
    }

    public async Task<string> RenewApprovalTokenAsync(Guid sessionId, Guid submissionId, Guid userId, CancellationToken ct = default)
    {
        var sub = await db.ServiceSubmissions
            .Include(s => s.Documents)
            .Include(s => s.Session)
            .FirstOrDefaultAsync(s => s.Id == submissionId && s.SessionId == sessionId && s.Session!.UserId == userId, ct)
            ?? throw new UserErrorException(localizer["A jóváhagyási lépés nem található."]);

        Guid jobId = sub.RemoteJobId
            ?? sub.Documents.FirstOrDefault(d => d.RemoteJobId.HasValue)?.RemoteJobId
            ?? throw new UserErrorException(localizer["Nincs megújítható távoli feladat."]);

        string newToken = await signClient.RenewApprovalTokenAsync(jobId, ct);
        tokenCache.Set(userId, sub.Id, newToken);
        return newToken;
    }

    public async Task CancelSessionAsync(Guid sessionId, Guid userId, string? ipAddress, CancellationToken ct = default)
    {
        var session = await db.SigningSessions
            .Include(s => s.User)
            .Include(s => s.Submissions)
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId && !s.IsDeleted, ct)
            ?? throw new UserErrorException(localizer["A menet nem található."]);

        foreach (var sub in session.Submissions)
        {
            tokenCache.Remove(userId, sub.Id);
            await DeleteRemoteWithRetryAsync(sub, ct);
            if (sub.Status is SubmissionStatus.Pending or SubmissionStatus.Queued or SubmissionStatus.Running or SubmissionStatus.AwaitingApproval)
            {
                sub.Status = SubmissionStatus.Cancelled;
            }
        }

        // Documents signed before the cancel stay downloadable until the session expires; the rest goes now.
        foreach (var doc in session.Documents)
        {
            storage.TryDeleteFile(doc.StoredInputPath);
            if (doc.Status != DocumentStatus.Done)
            {
                storage.TryDeleteFile(doc.StoredOutputPath);
                doc.Status = DocumentStatus.Cancelled;
            }
        }
        if (session.Documents.All(d => d.Status != DocumentStatus.Done))
        {
            storage.DeleteSessionFiles(session);
        }

        var settings = await settingsService.GetAsync(ct);
        session.Status = SessionStatus.Cancelled;
        session.CompletedAt = DateTimeOffset.UtcNow;
        session.ExpiresAt = session.CompletedAt.Value.AddHours(settings.RetentionHours);
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(AuditEvents.SigningCancelled, userId, session.User?.UserName, $"SessionId={session.Id}", ipAddress: ipAddress, ct: ct);
    }

    public async Task DeleteSessionNowAsync(Guid sessionId, Guid userId, string? ipAddress, CancellationToken ct = default)
    {
        var session = await db.SigningSessions
            .Include(s => s.User)
            .Include(s => s.Submissions)
            .Include(s => s.Documents)
            .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId && !s.IsDeleted, ct)
            ?? throw new UserErrorException(localizer["A menet nem található."]);

        foreach (var sub in session.Submissions)
        {
            tokenCache.Remove(userId, sub.Id);
            await DeleteRemoteWithRetryAsync(sub, ct);
        }

        storage.DeleteSessionFiles(session);
        session.IsDeleted = true;
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(
            AuditEvents.SessionDeletedNow,
            userId,
            session.User?.UserName,
            $"SessionId={session.Id}",
            session.Documents.FirstOrDefault()?.OutputSha256,
            ipAddress,
            ct: ct);
    }

    private async Task CleanupTestSessionAsync(SigningSession session, CancellationToken ct)
    {
        foreach (var sub in session.Submissions)
        {
            tokenCache.Remove(session.UserId, sub.Id);
            await DeleteRemoteWithRetryAsync(sub, ct);
        }
        storage.DeleteSessionFiles(session);
        session.IsDeleted = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteRemoteWithRetryAsync(ServiceSubmission sub, CancellationToken ct)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (sub.Kind == SubmissionKind.PadesBatch && sub.RemoteBatchId is { } batchId)
                {
                    await signClient.DeleteBatchAsync(batchId, ct);
                }
                else if (sub.RemoteJobId is { } jobId)
                {
                    await signClient.DeleteJobAsync(jobId, ct);
                }
                return;
            }
            catch (SignServiceException ex) when (ex.StatusCode == 409 && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (Exception ex) when (ex is SignServiceException or HttpRequestException)
            {
                logger.LogWarning(ex, "Remote delete failed for submission {SubmissionId}", sub.Id);
                return;
            }
        }
    }

    private string NormalizeClauseFileName(string? clauseFileName)
    {
        string name = string.IsNullOrWhiteSpace(clauseFileName) ? "zaradek.txt" : clauseFileName.Trim();
        if (name.Length > 200 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new UserErrorException(localizer["A záradék fájlneve érvénytelen."]);
        }
        return name;
    }

    private string NormalizeExtensionLevel(string? targetLevel)
    {
        string level = (targetLevel ?? string.Empty).Trim().ToLowerInvariant();
        return level is "b-t" or "b-lt" or "b-lta"
            ? level
            : throw new UserErrorException(localizer["A kiterjesztés szintje B-T, B-LT vagy B-LTA lehet."]);
    }

    private static SubmissionStatus DeriveBatchSubmissionStatus(Batch batch)
    {
        if (batch.Approval is not null && batch.Jobs.Any(j => j.Status == JobStatus.AwaitingApproval))
        {
            return SubmissionStatus.AwaitingApproval;
        }
        if (batch.Jobs.Any(j => j.Status == JobStatus.Running))
        {
            return SubmissionStatus.Running;
        }
        if (batch.Jobs.Any(j => j.Status == JobStatus.Queued))
        {
            return SubmissionStatus.Queued;
        }
        // Finished: Done if anything was signed; the failed documents keep their own Failed status.
        return batch.Jobs.Any(j => j.Status == JobStatus.Done) ? SubmissionStatus.Done : SubmissionStatus.Failed;
    }

    private static SubmissionStatus ToSubmissionStatus(JobStatus status) => status switch
    {
        JobStatus.AwaitingApproval => SubmissionStatus.AwaitingApproval,
        JobStatus.Running => SubmissionStatus.Running,
        JobStatus.Done => SubmissionStatus.Done,
        JobStatus.Failed => SubmissionStatus.Failed,
        _ => SubmissionStatus.Queued
    };

    private static void FailSubmission(ServiceSubmission sub, string message)
    {
        sub.Status = SubmissionStatus.Failed;
        sub.ErrorMessage = message;
        sub.UpdatedAt = DateTimeOffset.UtcNow;
        foreach (var d in sub.Documents)
        {
            d.Status = DocumentStatus.Failed;
            d.ErrorMessage = message;
        }
    }

    /// <summary>
    /// After a failed start: the submission that failed and the ones not sent yet become Failed; the ones already
    /// sent go on, and the session status follows from them.
    /// </summary>
    private async Task FailUndispatchedAsync(SigningSession session, Exception ex, SystemSettings settings, CancellationToken ct)
    {
        string message = ex is UserErrorException
            ? ex.Message
            : localizer["A dokumentumok beküldése a hitelesítő szolgáltatásnak nem sikerült."];
        foreach (var sub in session.Submissions.Where(s => s.Status == SubmissionStatus.Pending))
        {
            FailSubmission(sub, message);
        }
        UpdateAggregateSessionStatus(session, settings, isBackgroundPoll: false);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>A job with one result (ASiC container or extended PDF): every document of the submission shares it.</summary>
    private async Task StoreSingleJobResultAsync(SigningSession session, ServiceSubmission sub, Guid jobId, CancellationToken ct)
    {
        var firstDoc = sub.Documents.FirstOrDefault();
        if (firstDoc is null || !string.IsNullOrWhiteSpace(firstDoc.StoredOutputPath))
        {
            return;
        }
        await DownloadAndStoreJobResultAsync(session, firstDoc, jobId, ct);
        foreach (var sibling in sub.Documents.Skip(1))
        {
            sibling.Status = DocumentStatus.Done;
            sibling.StoredOutputPath = firstDoc.StoredOutputPath;
            sibling.OutputSha256 = firstDoc.OutputSha256;
            sibling.OutputFileName = firstDoc.OutputFileName;
            storage.TryDeleteFile(sibling.StoredInputPath);
        }
    }

    private static DocumentStatus MapJobStatus(JobStatus status) => status switch
    {
        JobStatus.Queued => DocumentStatus.Queued,
        JobStatus.Running => DocumentStatus.Running,
        JobStatus.Done => DocumentStatus.Done,
        JobStatus.Failed => DocumentStatus.Failed,
        _ => DocumentStatus.Pending
    };
}
