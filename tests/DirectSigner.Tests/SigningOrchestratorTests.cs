using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using DirectSigner.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using SignService.Client;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace DirectSigner.Tests;

public sealed class SigningOrchestratorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ds-orch-" + Guid.NewGuid().ToString("N"));

    private static AppDbContext CreateDb()
    {
        var opts = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase("ds-orch-" + Guid.NewGuid().ToString("N"))
            .Options;
        return new AppDbContext(opts);
    }

    private FileStorageService CreateStorage() =>
        new(MSOptions.Create(new StorageOptions { RootPath = _tempRoot, MaxFileSizeMb = 50, MaxFilesPerSession = 20 }),
            new FakeEnv(_tempRoot), TestLocalizer.Instance, NullLogger<FileStorageService>.Instance);

    [Fact]
    public async Task SealMode_MixedPdfAndSingleAsic_SubmitsBothDownloadsAndCleansDrafts()
    {
        await using var db = CreateDb();
        using var mc = new MemoryCache(new MemoryCacheOptions());
        var storage = CreateStorage();
        var tokenCache = new ApprovalTokenCache(mc);

        var user = new AppUser
        {
            Id = Guid.NewGuid(),
            UserName = "teszt.user",
            FullName = "Teszt Felhasználó",
            IsActive = true
        };
        db.Users.Add(user);
        db.UserAllowedStamps.Add(new UserAllowedStamp { UserId = user.Id, SigningKeyName = "company-seal" });
        await db.SaveChangesAsync();

        var batchId = Guid.NewGuid();
        var pdfJobId = Guid.NewGuid();
        var asicJobId = Guid.NewGuid();
        var handler = new FakeSignServiceHandler(batchId, pdfJobId, asicJobId, personalApproval: false);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://sign.local/") };
        var signClient = new SignServiceClient(http, "api-key");

        var settingsSvc = new SettingsService(db);
        var keyCatalog = new KeyCatalogService(signClient, db, mc, NullLogger<KeyCatalogService>.Instance, TestLocalizer.Instance);
        var audit = new AuditService(db);
        var orch = new SigningOrchestrator(db, signClient, keyCatalog, settingsSvc, storage, tokenCache, audit, NullLogger<SigningOrchestrator>.Instance, TestLocalizer.Instance);

        var draft = await orch.GetOrCreateDraftSessionAsync(user.Id, null);
        var d1 = Guid.NewGuid();
        var s1 = await storage.SaveDraftFileAsync(draft.Id, d1, "szerzodes.pdf", new MemoryStream(FileStorageService.GenerateMinimalTestPdf("A")));
        var d2 = Guid.NewGuid();
        var s2 = await storage.SaveDraftFileAsync(draft.Id, d2, "a.txt", new MemoryStream("hello"u8.ToArray()));
        var d3 = Guid.NewGuid();
        var s3 = await storage.SaveDraftFileAsync(draft.Id, d3, "b.xml", new MemoryStream("<x/>"u8.ToArray()));

        db.SessionDocuments.AddRange(
            new SessionDocument { Id = d1, SessionId = draft.Id, OriginalFileName = s1.SafeFileName, IsPdf = true, FileSizeBytes = s1.SizeBytes, InputSha256 = s1.Sha256Hex, StoredInputPath = s1.StoredPath, Status = DocumentStatus.Draft },
            new SessionDocument { Id = d2, SessionId = draft.Id, OriginalFileName = s2.SafeFileName, IsPdf = false, FileSizeBytes = s2.SizeBytes, InputSha256 = s2.Sha256Hex, StoredInputPath = s2.StoredPath, Status = DocumentStatus.Draft },
            new SessionDocument { Id = d3, SessionId = draft.Id, OriginalFileName = s3.SafeFileName, IsPdf = false, FileSizeBytes = s3.SizeBytes, InputSha256 = s3.Sha256Hex, StoredInputPath = s3.StoredPath, Status = DocumentStatus.Draft });
        await db.SaveChangesAsync();

        await orch.StartSessionAsync(draft.Id, user, SigningMode.Seal, "company-seal", "b-lta",
            visibleSignature: false, AsicGrouping.SingleContainer, "127.0.0.1",
            clauseText: "Hiteles másolat.", clauseFileName: "zaradek.txt", clauseMode: "annotation");

        Assert.Equal("none", handler.LastAppearanceHeader);
        Assert.Equal("Hiteles másolat.",
            Encoding.UTF8.GetString(Convert.FromBase64String(handler.BatchClauseHeader!)));
        Assert.Equal("zaradek.txt",
            Encoding.UTF8.GetString(Convert.FromBase64String(handler.BatchClauseNameHeader!)));
        Assert.Equal("annotation", handler.BatchClauseModeHeader);
        Assert.Null(handler.AsicClauseHeader);
        Assert.Equal(2, handler.IdempotencyKeys.Distinct().Count());

        var refreshed = await orch.RefreshSessionAsync(draft.Id, user.Id);
        Assert.Equal(SessionStatus.Completed, refreshed.Status);
        Assert.Equal("Hiteles másolat.", refreshed.ClauseText);
        Assert.Equal("zaradek.txt", refreshed.ClauseFileName);
        Assert.Equal("annotation", refreshed.ClauseMode);
        Assert.All(refreshed.Documents, d => Assert.Equal(DocumentStatus.Done, d.Status));
        Assert.All(refreshed.Documents, d => Assert.True(File.Exists(d.StoredOutputPath)));

        var outputs = SessionOutputHelper.BuildOutputEntries(refreshed);
        Assert.Equal(2, outputs.Count); // 1 PDF + 1 deduplicated common ASiC-E

        // Delete now removes local files and calls remote DELETE
        await orch.DeleteSessionNowAsync(draft.Id, user.Id, "127.0.0.1");
        Assert.True(refreshed.IsDeleted);
        Assert.Contains(batchId, handler.DeletedBatchIds);
        Assert.Contains(asicJobId, handler.DeletedJobIds);
        Assert.All(refreshed.Documents, d => Assert.False(File.Exists(d.StoredOutputPath)));
    }

    [Fact]
    public async Task PersonalMode_DispatchesSequentially_AndKeepsTokenOutOfDatabase()
    {
        await using var db = CreateDb();
        using var mc = new MemoryCache(new MemoryCacheOptions());
        var storage = CreateStorage();
        var tokenCache = new ApprovalTokenCache(mc);

        var user = new AppUser
        {
            Id = Guid.NewGuid(),
            UserName = "signer.anna",
            FullName = "Aláíró Anna",
            IsActive = true,
            PersonalSigningEnabled = true,
            ExpectedSignerIdentifier = "serialNumber:PNOHU-998877"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var batchId = Guid.NewGuid();
        var pdfJobId = Guid.NewGuid();
        var asicJobId = Guid.NewGuid();
        var handler = new FakeSignServiceHandler(batchId, pdfJobId, asicJobId, personalApproval: true);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://sign.local/") };
        var signClient = new SignServiceClient(http, "api-key");

        var orch = new SigningOrchestrator(
            db, signClient,
            new KeyCatalogService(signClient, db, mc, NullLogger<KeyCatalogService>.Instance, TestLocalizer.Instance),
            new SettingsService(db),
            storage, tokenCache, new AuditService(db), NullLogger<SigningOrchestrator>.Instance, TestLocalizer.Instance);

        var draft = await orch.GetOrCreateDraftSessionAsync(user.Id, null);
        var d1 = Guid.NewGuid();
        var s1 = await storage.SaveDraftFileAsync(draft.Id, d1, "egy.pdf", new MemoryStream(FileStorageService.GenerateMinimalTestPdf("1")));
        var d2 = Guid.NewGuid();
        var s2 = await storage.SaveDraftFileAsync(draft.Id, d2, "ketto.txt", new MemoryStream("abc"u8.ToArray()));
        db.SessionDocuments.AddRange(
            new SessionDocument { Id = d1, SessionId = draft.Id, OriginalFileName = s1.SafeFileName, IsPdf = true, FileSizeBytes = s1.SizeBytes, InputSha256 = s1.Sha256Hex, StoredInputPath = s1.StoredPath, Status = DocumentStatus.Draft },
            new SessionDocument { Id = d2, SessionId = draft.Id, OriginalFileName = s2.SafeFileName, IsPdf = false, FileSizeBytes = s2.SizeBytes, InputSha256 = s2.Sha256Hex, StoredInputPath = s2.StoredPath, Status = DocumentStatus.Draft });
        await db.SaveChangesAsync();

        await orch.StartSessionAsync(draft.Id, user, SigningMode.Personal, null, "b-lt", visibleSignature: true, AsicGrouping.SingleContainer, "10.0.0.5");

        var subs = await db.ServiceSubmissions.Where(s => s.SessionId == draft.Id).OrderBy(s => s.SequenceOrder).ToListAsync();
        Assert.Equal(2, subs.Count);
        Assert.Equal(SubmissionStatus.AwaitingApproval, subs[0].Status);
        Assert.Equal(SubmissionStatus.Pending, subs[1].Status); // Not dispatched until step 1 completes
        Assert.Equal("tok-step-1", tokenCache.Get(user.Id, subs[0].Id));
        Assert.DoesNotContain("tok-step-1", subs[0].ApprovalLink ?? "");
        Assert.Equal("serialNumber:PNOHU-998877", handler.LastExpectedSignerHeader);

        // Complete step 1 remotely -> RefreshSessionAsync downloads step 1 AND automatically dispatches step 2!
        handler.Step1Done = true;
        var sessionAfterStep1 = await orch.RefreshSessionAsync(draft.Id, user.Id);
        Assert.Equal(SessionStatus.AwaitingApproval, sessionAfterStep1.Status);
        Assert.Equal(SubmissionStatus.Done, subs[0].Status);
        Assert.Equal(SubmissionStatus.AwaitingApproval, subs[1].Status);
        Assert.Null(tokenCache.Get(user.Id, subs[0].Id));
        Assert.Equal("tok-step-2", tokenCache.Get(user.Id, subs[1].Id));
    }

    [Fact]
    public async Task PersonalMode_FailedFirstStep_FailsTheRestAndStartsRetention()
    {
        var (db, orch, handler, user, draftId) = await CreatePersonalSessionAsync();
        await using var _ = db;

        handler.Step1Failed = true;
        var session = await orch.RefreshSessionAsync(draftId, user.Id);

        Assert.Equal(SessionStatus.Failed, session.Status);
        Assert.All(session.Submissions, s => Assert.Equal(SubmissionStatus.Failed, s.Status));
        Assert.All(session.Documents, d => Assert.Equal(DocumentStatus.Failed, d.Status));
        Assert.NotNull(session.ExpiresAt);
        Assert.Single(handler.IdempotencyKeys); // the second step was never sent
    }

    [Fact]
    public async Task Cancel_KeepsSignedDocumentsUntilExpiry()
    {
        var (db, orch, handler, user, draftId) = await CreatePersonalSessionAsync();
        await using var _ = db;

        handler.Step1Done = true;
        await orch.RefreshSessionAsync(draftId, user.Id);
        await orch.CancelSessionAsync(draftId, user.Id, "10.0.0.5");

        var session = await db.SigningSessions.Include(s => s.Documents).SingleAsync(s => s.Id == draftId);
        Assert.Equal(SessionStatus.Cancelled, session.Status);
        Assert.NotNull(session.ExpiresAt);
        var signed = session.Documents.Single(d => d.IsPdf);
        Assert.Equal(DocumentStatus.Done, signed.Status);
        Assert.True(File.Exists(signed.StoredOutputPath));
        var rest = session.Documents.Single(d => !d.IsPdf);
        Assert.Equal(DocumentStatus.Cancelled, rest.Status);
        Assert.False(File.Exists(rest.StoredInputPath));
    }

    [Fact]
    public async Task SealMode_FailedDispatch_FailsTheSessionInsteadOfLeavingADraft()
    {
        await using var db = CreateDb();
        using var mc = new MemoryCache(new MemoryCacheOptions());
        var storage = CreateStorage();
        var user = new AppUser { Id = Guid.NewGuid(), UserName = "teszt.user", FullName = "Teszt", IsActive = true };
        db.Users.Add(user);
        db.UserAllowedStamps.Add(new UserAllowedStamp { UserId = user.Id, SigningKeyName = "company-seal" });
        await db.SaveChangesAsync();

        var handler = new FakeSignServiceHandler(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), personalApproval: false)
        {
            FailBatchPost = true
        };
        var orch = CreateOrchestrator(db, mc, storage, handler);

        var draft = await orch.GetOrCreateDraftSessionAsync(user.Id, null);
        await AddDocumentAsync(db, storage, draft.Id, "egy.pdf", FileStorageService.GenerateMinimalTestPdf("1"), isPdf: true);
        await AddDocumentAsync(db, storage, draft.Id, "ketto.txt", "abc"u8.ToArray(), isPdf: false);

        await Assert.ThrowsAsync<SignServiceException>(() => orch.StartSessionAsync(draft.Id, user, SigningMode.Seal,
            "company-seal", "b-b", visibleSignature: false, AsicGrouping.SingleContainer, "127.0.0.1"));

        var session = await db.SigningSessions.Include(s => s.Submissions).SingleAsync(s => s.Id == draft.Id);
        Assert.NotEqual(SessionStatus.Draft, session.Status);
        Assert.All(session.Submissions, s => Assert.Equal(SubmissionStatus.Failed, s.Status));
        Assert.Equal(SessionStatus.Failed, session.Status);
        Assert.NotNull(session.ExpiresAt);
    }

    private SigningOrchestrator CreateOrchestrator(AppDbContext db, MemoryCache mc, FileStorageService storage,
        FakeSignServiceHandler handler)
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://sign.local/") };
        var signClient = new SignServiceClient(http, "api-key");
        return new SigningOrchestrator(
            db, signClient,
            new KeyCatalogService(signClient, db, mc, NullLogger<KeyCatalogService>.Instance, TestLocalizer.Instance),
            new SettingsService(db),
            storage, new ApprovalTokenCache(mc), new AuditService(db), NullLogger<SigningOrchestrator>.Instance,
            TestLocalizer.Instance);
    }

    private static async Task AddDocumentAsync(AppDbContext db, FileStorageService storage, Guid sessionId,
        string name, byte[] content, bool isPdf)
    {
        var id = Guid.NewGuid();
        var saved = await storage.SaveDraftFileAsync(sessionId, id, name, new MemoryStream(content));
        db.SessionDocuments.Add(new SessionDocument
        {
            Id = id, SessionId = sessionId, OriginalFileName = saved.SafeFileName, IsPdf = isPdf,
            FileSizeBytes = saved.SizeBytes, InputSha256 = saved.Sha256Hex, StoredInputPath = saved.StoredPath,
            Status = DocumentStatus.Draft
        });
        await db.SaveChangesAsync();
    }

    /// <summary>A started personal session with a PDF (step 1, awaiting approval) and a text file (step 2).</summary>
    private async Task<(AppDbContext Db, SigningOrchestrator Orch, FakeSignServiceHandler Handler, AppUser User, Guid SessionId)>
        CreatePersonalSessionAsync()
    {
        var db = CreateDb();
        var mc = new MemoryCache(new MemoryCacheOptions());
        var storage = CreateStorage();
        var user = new AppUser
        {
            Id = Guid.NewGuid(), UserName = "signer.anna", FullName = "Aláíró Anna", IsActive = true,
            PersonalSigningEnabled = true, ExpectedSignerIdentifier = "serialNumber:PNOHU-998877"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var handler = new FakeSignServiceHandler(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), personalApproval: true);
        var orch = CreateOrchestrator(db, mc, storage, handler);
        var draft = await orch.GetOrCreateDraftSessionAsync(user.Id, null);
        await AddDocumentAsync(db, storage, draft.Id, "egy.pdf", FileStorageService.GenerateMinimalTestPdf("1"), isPdf: true);
        await AddDocumentAsync(db, storage, draft.Id, "ketto.txt", "abc"u8.ToArray(), isPdf: false);
        await orch.StartSessionAsync(draft.Id, user, SigningMode.Personal, null, "b-lt", visibleSignature: false,
            AsicGrouping.SingleContainer, "10.0.0.5");
        return (db, orch, handler, user, draft.Id);
    }

    [Fact]
    public async Task ExtensionDraft_SubmitsPadesExtendAndDownloadsResult()
    {
        await using var db = CreateDb();
        using var mc = new MemoryCache(new MemoryCacheOptions());
        var storage = CreateStorage();
        var tokenCache = new ApprovalTokenCache(mc);

        var user = new AppUser
        {
            Id = Guid.NewGuid(),
            UserName = "extend.user",
            FullName = "Kiterjesztő Felhasználó",
            IsActive = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var extendJobId = Guid.NewGuid();
        var handler = new FakeSignServiceHandler(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), personalApproval: false, extendJobId);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://sign.local/") };
        var signClient = new SignServiceClient(http, "api-key");
        var orch = new SigningOrchestrator(
            db, signClient,
            new KeyCatalogService(signClient, db, mc, NullLogger<KeyCatalogService>.Instance, TestLocalizer.Instance),
            new SettingsService(db), storage, tokenCache, new AuditService(db),
            NullLogger<SigningOrchestrator>.Instance, TestLocalizer.Instance);

        await using var source = new MemoryStream(FileStorageService.GenerateMinimalTestPdf("Kiterjesztés"));
        var draft = await orch.CreateExtensionDraftAsync(user, "alairt.pdf", source);

        Assert.Equal(SessionOperation.Extend, draft.Operation);
        Assert.Single(draft.Documents);

        await orch.StartExtensionAsync(draft.Id, user, "b-lta", "masik", "127.0.0.1");
        var refreshed = await orch.RefreshSessionAsync(draft.Id, user.Id);

        Assert.Equal(SessionStatus.Completed, refreshed.Status);
        var doc = Assert.Single(refreshed.Documents);
        Assert.Equal(DocumentStatus.Done, doc.Status);
        Assert.True(File.Exists(doc.StoredOutputPath));
        Assert.Equal("/api/v1/jobs/pades/b-lta/extend", handler.LastExtendPath);
        Assert.Equal("masik", handler.LastExtendTsaProfile);
        Assert.Equal("masik", refreshed.TsaProfile);
        Assert.Contains(db.AuditLogs, a => a.EventType == AuditEvents.ExtensionStarted);
        Assert.Contains(db.AuditLogs, a => a.EventType == AuditEvents.ExtensionCompleted);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeEnv(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Tests";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeSignServiceHandler(
        Guid batchId, Guid pdfJobId, Guid asicJobId, bool personalApproval, Guid? extendJobId = null)
        : HttpMessageHandler
    {
        public Guid ExtendJobId { get; } = extendJobId ?? Guid.NewGuid();
        public bool Step1Done { get; set; }
        public bool Step1Failed { get; set; }
        public bool FailBatchPost { get; set; }
        public string? LastAppearanceHeader { get; private set; }
        public string? LastExpectedSignerHeader { get; private set; }
        public string? LastExtendPath { get; private set; }
        public string? LastExtendTsaProfile { get; private set; }
        public List<string> IdempotencyKeys { get; } = [];
        public HashSet<Guid> DeletedBatchIds { get; } = [];
        public HashSet<Guid> DeletedJobIds { get; } = [];
        public string? BatchClauseHeader { get; private set; }
        public string? BatchClauseNameHeader { get; private set; }
        public string? BatchClauseModeHeader { get; private set; }
        public string? AsicClauseHeader { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (request.Headers.TryGetValues("Idempotency-Key", out var idem))
            {
                IdempotencyKeys.Add(idem.First());
            }
            if (request.Headers.TryGetValues("Signature-Appearance", out var app))
            {
                LastAppearanceHeader = app.First();
            }
            if (request.Headers.TryGetValues("Expected-Signer", out var exp))
            {
                LastExpectedSignerHeader = exp.First();
            }

            if (request.Method == HttpMethod.Get && path == "/api/v1/keys")
            {
                var keys = new KeyList(
                [
                    new SigningKeyInfo("company-seal", "pkcs11", false, new CertificateInfo("Teszt Cég", "Teszt Kft.", "CN=Teszt Cég", "CA", "1", "abc", DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(365)), "default"),
                    new SigningKeyInfo("client", "client", true, null, null)
                ], ["default", "compact"]);
                return JsonOk(keys);
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/batch", StringComparison.Ordinal))
            {
                if (FailBatchPost)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("{\"error\":\"boom\"}", Encoding.UTF8, "application/json")
                    });
                }
                BatchClauseHeader = Header(request, "Clause");
                BatchClauseNameHeader = Header(request, "Clause-Name");
                BatchClauseModeHeader = Header(request, "Clause-Mode");
                var status = personalApproval ? JobStatus.AwaitingApproval : JobStatus.Done;
                var approval = personalApproval ? new Approval("sign", DateTimeOffset.UtcNow.AddMinutes(10), "sign-client://sign?url=http://localhost", null, "tok-step-1") : null;
                var batch = new Batch(batchId, personalApproval ? "OPEN" : "DONE", 1, new(), approval,
                    [new Job(pdfJobId, status, "b-lta", 1, DateTimeOffset.UtcNow, null, null, null, null, "szerzodes.pdf", null, null, null, null, null, null, approval, batchId, "PAdES")]);
                return JsonOk(batch);
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/extend", StringComparison.Ordinal))
            {
                LastExtendPath = path;
                LastExtendTsaProfile = Header(request, "Tsa-Profile");
                var job = new Job(ExtendJobId, JobStatus.Done, "PAdES_BASELINE_LTA", 1,
                    DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, "alairt.pdf",
                    null, null, null, null, null, null, null, null, "pades");
                return JsonOk(job);
            }

            if (request.Method == HttpMethod.Post && path.Contains("/jobs/asic-e/", StringComparison.Ordinal))
            {
                AsicClauseHeader = Header(request, "Clause");
                var status = personalApproval ? JobStatus.AwaitingApproval : JobStatus.Done;
                var approval = personalApproval ? new Approval("sign", DateTimeOffset.UtcNow.AddMinutes(10), "sign-client://sign?url=http://localhost", null, "tok-step-2") : null;
                var job = new Job(asicJobId, status, "b-lt", 1, DateTimeOffset.UtcNow, null, null, null, null, "a.txt", null, null, null, null, null, null, approval, null, "ASiC-E");
                return JsonOk(job);
            }

            if (request.Method == HttpMethod.Get && path == $"/api/v1/batches/{batchId}")
            {
                bool done = !personalApproval || Step1Done;
                var status = Step1Failed ? JobStatus.Failed : done ? JobStatus.Done : JobStatus.AwaitingApproval;
                string? error = Step1Failed ? "approval rejected" : null;
                var batch = new Batch(batchId, done || Step1Failed ? "DONE" : "OPEN", 1, new(), null,
                    [new Job(pdfJobId, status, "b-lt", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, error, null, null, "szerzodes.pdf", null, null, null, null, null, null, null, batchId, "PAdES")]);
                return JsonOk(batch);
            }

            if (request.Method == HttpMethod.Get && path == $"/api/v1/jobs/{asicJobId}")
            {
                var status = personalApproval ? JobStatus.AwaitingApproval : JobStatus.Done;
                var job = new Job(asicJobId, status, "b-lt", 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, "a.txt", null, null, null, null, null, null, null, null, "ASiC-E");
                return JsonOk(job);
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/result", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent("%PDF-1.7\nSIGNED"u8.ToArray())
                });
            }

            if (request.Method == HttpMethod.Delete && path == $"/api/v1/batches/{batchId}")
            {
                DeletedBatchIds.Add(batchId);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            if (request.Method == HttpMethod.Delete && path == $"/api/v1/jobs/{asicJobId}")
            {
                DeletedJobIds.Add(asicJobId);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static string? Header(HttpRequestMessage request, string name) =>
            request.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null;

        private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
        {
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) }
        };

        private static Task<HttpResponseMessage> JsonOk<T>(T payload)
        {
            string json = JsonSerializer.Serialize(payload, JsonOpts);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
