using System.IO.Compression;
using System.Text;
using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using DirectSigner.Web.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace DirectSigner.Tests;

public sealed class FileStorageServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "ds-tests-" + Guid.NewGuid().ToString("N"));

    private FileStorageService CreateService(int maxMb = 1) =>
        new(MSOptions.Create(new StorageOptions
        {
            RootPath = _tempRoot,
            MaxFileSizeMb = maxMb,
            MaxFilesPerSession = 20
        }), new FakeHostEnvironment(_tempRoot), TestLocalizer.Instance,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FileStorageService>.Instance);

    [Fact]
    public async Task SaveDraftFileAsync_AcceptsValidPdf_AndComputesSha256()
    {
        var svc = CreateService();
        byte[] pdfBytes = FileStorageService.GenerateMinimalTestPdf("Teszt");
        await using var ms = new MemoryStream(pdfBytes);

        var stored = await svc.SaveDraftFileAsync(Guid.NewGuid(), Guid.NewGuid(), "szerződés.pdf", ms);

        Assert.True(stored.IsPdf);
        Assert.Equal("szerződés.pdf", stored.SafeFileName);
        Assert.Equal(pdfBytes.Length, stored.SizeBytes);
        Assert.Equal(64, stored.Sha256Hex.Length);
        Assert.True(File.Exists(stored.StoredPath));
    }

    [Fact]
    public async Task SaveDraftFileAsync_RejectsSpoofedPdfWithoutMagicBytes()
    {
        var svc = CreateService();
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes("Ez nem egy valodi PDF fajl"));

        var ex = await Assert.ThrowsAsync<UserErrorException>(() =>
            svc.SaveDraftFileAsync(Guid.NewGuid(), Guid.NewGuid(), "hamis.pdf", ms));

        Assert.Contains("nem érvényes PDF", ex.Message);
    }

    [Fact]
    public async Task SaveDraftFileAsync_AllowsNonPdfFiles()
    {
        var svc = CreateService();
        await using var ms = new MemoryStream(Encoding.UTF8.GetBytes("<adat>teszt</adat>"));

        var stored = await svc.SaveDraftFileAsync(Guid.NewGuid(), Guid.NewGuid(), "adatok.xml", ms);

        Assert.False(stored.IsPdf);
        Assert.Equal("adatok.xml", stored.SafeFileName);
    }

    [Fact]
    public async Task SaveDraftFileAsync_EnforcesMaxSizeAndCleansPartialFile()
    {
        var svc = CreateService(maxMb: 1);
        byte[] oversize = new byte[(1 * 1024 * 1024) + 128];
        Encoding.ASCII.GetBytes("%PDF-1.7\n").CopyTo(oversize, 0);
        var sessionId = Guid.NewGuid();
        var docId = Guid.NewGuid();

        await using var ms = new MemoryStream(oversize);
        await Assert.ThrowsAsync<UserErrorException>(() =>
            svc.SaveDraftFileAsync(sessionId, docId, "nagy.pdf", ms));

        string draftDir = Path.Combine(_tempRoot, "drafts", sessionId.ToString("N"));
        if (Directory.Exists(draftDir))
        {
            Assert.Empty(Directory.GetFiles(draftDir));
        }
    }

    [Fact]
    public void BuildOutputFileName_FollowsNamingRules()
    {
        Assert.Equal("szerződés_hitelesitett.pdf", CreateService().BuildOutputFileName("szerződés.pdf", isPdf: true));
        Assert.Equal("jegyzőkönyv.asice", CreateService().BuildOutputFileName("jegyzőkönyv.txt", isPdf: false));
        string common = CreateService().BuildOutputFileName("x", isPdf: false, sequenceOrder: 2, isCommonAsic: true);
        Assert.StartsWith("dokumentumok_", common);
        Assert.EndsWith("_2.asice", common);
    }

    [Fact]
    public async Task WriteZipAsync_DeduplicatesNamesAndIncludesDoneFiles()
    {
        var svc = CreateService();
        var sessionId = Guid.NewGuid();
        string p1 = svc.GetOutputFilePath(sessionId, Guid.NewGuid(), "a.pdf");
        string p2 = svc.GetOutputFilePath(sessionId, Guid.NewGuid(), "b.pdf");
        await File.WriteAllBytesAsync(p1, "PDF1"u8.ToArray());
        await File.WriteAllBytesAsync(p2, "PDF2"u8.ToArray());

        var docs = new[]
        {
            new SessionDocument { Status = DocumentStatus.Done, OutputFileName = "azonos_hitelesitett.pdf", StoredOutputPath = p1 },
            new SessionDocument { Status = DocumentStatus.Done, OutputFileName = "azonos_hitelesitett.pdf", StoredOutputPath = p2 },
            new SessionDocument { Status = DocumentStatus.Failed, OutputFileName = "hibas.pdf" }
        };

        await using var zipMs = new MemoryStream();
        await svc.WriteZipAsync(docs, zipMs);
        zipMs.Position = 0;

        using var archive = new ZipArchive(zipMs, ZipArchiveMode.Read);
        Assert.Equal(2, archive.Entries.Count);
        Assert.Contains(archive.Entries, e => e.Name == "azonos_hitelesitett.pdf");
        Assert.Contains(archive.Entries, e => e.Name == "azonos_hitelesitett (2).pdf");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeHostEnvironment(string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "DirectSigner.Tests";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
