using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;

namespace DirectSigner.Web.Services;

public sealed record StoredDraftFile(
    string SafeFileName,
    bool IsPdf,
    long SizeBytes,
    string Sha256Hex,
    string StoredPath);

public sealed class FileStorageService(
    IOptions<StorageOptions> options,
    IHostEnvironment env,
    IStringLocalizer<SharedResource> localizer,
    ILogger<FileStorageService> logger)
{
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private readonly StorageOptions _options = options.Value;

    public long MaxFileSizeBytes => (long)_options.MaxFileSizeMb * 1024 * 1024;
    public int MaxFilesPerSession => _options.MaxFilesPerSession;

    public string RootAbsolutePath => Path.IsPathRooted(_options.RootPath)
        ? _options.RootPath
        : Path.GetFullPath(Path.Combine(env.ContentRootPath, _options.RootPath));

    public async Task<StoredDraftFile> SaveDraftFileAsync(
        Guid sessionId,
        Guid documentId,
        string rawFileName,
        Stream source,
        CancellationToken ct = default)
    {
        string safeName = SanitizeFileName(rawFileName);
        bool hasPdfExtension = string.Equals(Path.GetExtension(safeName), ".pdf", StringComparison.OrdinalIgnoreCase);

        string dir = Path.Combine(RootAbsolutePath, "drafts", sessionId.ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{documentId:N}_{safeName}");

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long totalBytes = 0;
        byte[] headerWindow = new byte[1024];
        int headerWindowFilled = 0;

        try
        {
            await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            byte[] buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                totalBytes += read;
                if (totalBytes > MaxFileSizeBytes)
                {
                    throw new UserErrorException(
                        localizer["A fájl mérete meghaladja a(z) {0} MB korlátot.", _options.MaxFileSizeMb]);
                }

                if (headerWindowFilled < headerWindow.Length)
                {
                    int copyCount = Math.Min(read, headerWindow.Length - headerWindowFilled);
                    Buffer.BlockCopy(buffer, 0, headerWindow, headerWindowFilled, copyCount);
                    headerWindowFilled += copyCount;
                }

                sha.AppendData(buffer, 0, read);
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
            }
        }
        catch
        {
            TryDeleteFile(path);
            throw;
        }

        if (totalBytes == 0)
        {
            TryDeleteFile(path);
            throw new UserErrorException(localizer["Üres (0 bájtos) fájl nem tölthető fel."]);
        }

        bool hasPdfHeader = ContainsPdfMagic(headerWindow.AsSpan(0, headerWindowFilled));
        if (hasPdfExtension && !hasPdfHeader)
        {
            TryDeleteFile(path);
            throw new UserErrorException(
                localizer["A(z) „{0}” fájl kiterjesztése .pdf, de a tartalma nem érvényes PDF dokumentum.", safeName]);
        }

        string shaHex = Convert.ToHexStringLower(sha.GetHashAndReset());
        return new StoredDraftFile(safeName, hasPdfExtension && hasPdfHeader, totalBytes, shaHex, path);
    }

    public string GetOutputFilePath(Guid sessionId, Guid documentId, string outputFileName)
    {
        string dir = Path.Combine(RootAbsolutePath, "results", sessionId.ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{documentId:N}_{SanitizeFileName(outputFileName)}");
    }

    /// <summary>The download name, with words in the UI language of the request that started the session.</summary>
    public string BuildOutputFileName(string originalFileName, bool isPdf, int sequenceOrder = 1, bool isCommonAsic = false)
    {
        if (isCommonAsic)
        {
            string stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd_HHmm");
            string documents = localizer["dokumentumok"];
            return sequenceOrder > 1
                ? $"{documents}_{stamp}_{sequenceOrder}.asice"
                : $"{documents}_{stamp}.asice";
        }

        string baseName = BaseName(originalFileName);
        return isPdf ? $"{baseName}_{localizer["hitelesitett"]}.pdf" : $"{baseName}.asice";
    }

    public string BuildExtendedFileName(string originalFileName) =>
        $"{BaseName(originalFileName)}_{localizer["kiterjesztett"]}.pdf";

    private string BaseName(string originalFileName)
    {
        string baseName = Path.GetFileNameWithoutExtension(originalFileName);
        return string.IsNullOrWhiteSpace(baseName) ? localizer["dokumentum"] : baseName;
    }

    public static async Task<string> ComputeSha256Async(string filePath, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexStringLower(hash);
    }

    public async Task WriteZipAsync(IEnumerable<SessionDocument> documents, Stream outputStream, CancellationToken ct = default)
    {
        using var archive = new ZipArchive(outputStream, ZipArchiveMode.Create, leaveOpen: true);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var doc in documents)
        {
            if (doc.Status != DocumentStatus.Done || string.IsNullOrWhiteSpace(doc.StoredOutputPath) || !File.Exists(doc.StoredOutputPath))
            {
                continue;
            }

            string entryName = DeduplicateName(doc.OutputFileName ?? doc.OriginalFileName, usedNames);
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            await using var entryStream = entry.Open();
            await using var fileStream = new FileStream(doc.StoredOutputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            await fileStream.CopyToAsync(entryStream, ct);
        }
    }

    public void DeleteSessionFiles(SigningSession session)
    {
        foreach (var doc in session.Documents)
        {
            TryDeleteFile(doc.StoredInputPath);
            TryDeleteFile(doc.StoredOutputPath);
        }

        TryDeleteDirectory(Path.Combine(RootAbsolutePath, "drafts", session.Id.ToString("N")));
        TryDeleteDirectory(Path.Combine(RootAbsolutePath, "results", session.Id.ToString("N")));
    }

    /// <summary>Best effort; a failure is logged, since retention depends on these deletes.</summary>
    public void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not delete file {Path}", path);
        }
    }

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not delete directory {Path}", path);
        }
    }

    public static string SanitizeFileName(string rawFileName)
    {
        string name = Path.GetFileName(rawFileName).Trim();
        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }
        name = name.Replace('"', '_');
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "dokumentum.bin";
        }
        return name.Length > 180 ? name[^180..] : name;
    }

    public static bool ContainsPdfMagic(ReadOnlySpan<byte> headerBytes) =>
        headerBytes.IndexOf(PdfMagic) >= 0;

    private static string DeduplicateName(string fileName, HashSet<string> used)
    {
        if (used.Add(fileName))
        {
            return fileName;
        }
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        int counter = 2;
        while (true)
        {
            string candidate = $"{stem} ({counter}){ext}";
            if (used.Add(candidate))
            {
                return candidate;
            }
            counter++;
        }
    }

    /// <summary>Generates a minimal valid single-page PDF for the "Próba" personal signing test.</summary>
    public static byte[] GenerateMinimalTestPdf(string label)
    {
        string safeLabel = new string(label.Where(c => c is >= ' ' and <= '~' && c != '(' && c != ')').ToArray());
        if (string.IsNullOrWhiteSpace(safeLabel))
        {
            safeLabel = "Direct Signer Proba";
        }
        string content = $"BT /F1 18 Tf 72 720 Td ({safeLabel}) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        ];

        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets)
        {
            sb.Append($"{offset:D10} 00000 n \n");
        }
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
