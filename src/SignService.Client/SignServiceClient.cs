using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SignService.Client;

/// <summary>
/// Client of the sign-service REST API. The HttpClient needs BaseAddress (e.g. https://sign.example.hu:8097/) and a
/// Timeout above the longest wait used (long-poll waits at most 60 s). Thread-safe like HttpClient itself.
/// </summary>
public sealed class SignServiceClient
{
    public const string ApiKeyHeader = "X-Api-Key";
    private const int MaxWaitSeconds = 60;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };

    private readonly HttpClient _http;
    private readonly string _apiKey;

    public SignServiceClient(HttpClient http, string apiKey)
    {
        ArgumentNullException.ThrowIfNull(http.BaseAddress, "http.BaseAddress");
        _http = http;
        _apiKey = apiKey;
    }

    /// <summary>The keys this client may use, with certificate and expiry, and the appearance templates.</summary>
    public Task<KeyList> GetKeysAsync(CancellationToken ct = default) =>
        SendJsonAsync<KeyList>(Request(HttpMethod.Get, "api/v1/keys"), ct);

    /// <summary>Signs a PDF at once (PAdES) and writes the signed PDF to output. For large files use a job.</summary>
    /// <param name="level">b-b, b-t, b-lt or b-lta</param>
    public async Task<SignedInfo> SignPdfAsync(Stream pdf, Stream output, string level, SignOptions? options = null,
        CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, $"api/v1/pades/{level}", options);
        req.Content = PdfContent(pdf);
        using var resp = await SendAsync(req, ct, HttpCompletionOption.ResponseHeadersRead);
        await resp.Content.CopyToAsync(output, ct);
        string? expires = Header(resp, "Signature-Expires");
        return new SignedInfo(
            expires is null || expires == "null" ? null : DateTimeOffset.Parse(expires),
            Header(resp, "Signature-Expiry-Reason"));
    }

    /// <summary>One PDF as a job (PAdES). The same idempotency key returns the same job instead of a new one.</summary>
    public async Task<Job> SubmitPdfAsync(Stream pdf, string level, string idempotencyKey,
        SignOptions? options = null, CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, $"api/v1/jobs/pades/{level}", options, idempotencyKey);
        req.Content = PdfContent(pdf);
        return await SendJsonAsync<Job>(req, ct);
    }

    /// <summary>
    /// Raises every signature of a signed PDF to the requested level (T, LT or LTA) as a job.
    /// No signing key is needed; the service only adds DSS data and timestamps.
    /// </summary>
    public async Task<Job> SubmitPdfExtendAsync(Stream pdf, string level, string idempotencyKey,
        SignOptions? options = null, CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, $"api/v1/jobs/pades/{level}/extend", options, idempotencyKey);
        req.Content = PdfContent(pdf);
        return await SendJsonAsync<Job>(req, ct);
    }

    /// <summary>
    /// Several PDFs as one batch, one job each. With an approval key (personal signature) the response's
    /// <see cref="Batch.Approval"/> has the one token for all documents.
    /// </summary>
    public async Task<Batch> SubmitPdfBatchAsync(IReadOnlyList<UploadFile> files, string level,
        string idempotencyKey, SignOptions? options = null, CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, $"api/v1/jobs/pades/{level}/batch", options, idempotencyKey);
        req.Content = Multipart(files, "document", "application/pdf");
        return await SendJsonAsync<Batch>(req, ct);
    }

    /// <summary>Files of any type in one ASiC-E container, signed once, as a job.</summary>
    /// <param name="container">xades (default) or cades signature inside the container</param>
    public async Task<Job> SubmitAsicEAsync(IReadOnlyList<UploadFile> files, string level, string idempotencyKey,
        SignOptions? options = null, string container = "xades", CancellationToken ct = default)
    {
        var req = Request(HttpMethod.Post, $"api/v1/jobs/asic-e/{level}?container={container}", options,
            idempotencyKey);
        req.Content = Multipart(files, "document", "application/octet-stream");
        return await SendJsonAsync<Job>(req, ct);
    }

    /// <summary>
    /// The job, or null if it does not exist (or was deleted). With waitSeconds the service answers as soon as the
    /// status differs from known (default: the current one), at the latest after waitSeconds (at most 60).
    /// </summary>
    public async Task<Job?> GetJobAsync(Guid id, int waitSeconds = 0, JobStatus? known = null,
        CancellationToken ct = default)
    {
        string query = waitSeconds > 0 ? $"?wait={Math.Min(waitSeconds, MaxWaitSeconds)}" : "";
        if (waitSeconds > 0 && known is not null)
        {
            query += "&known=" + JsonNamingPolicy.SnakeCaseUpper.ConvertName(known.ToString()!);
        }
        return await SendJsonOrNullAsync<Job>(Request(HttpMethod.Get, $"api/v1/jobs/{id}{query}"), ct);
    }

    /// <summary>Waits until the job is DONE or FAILED (or AWAITING_APPROVAL, if stopAtApproval).</summary>
    public async Task<Job> WaitForJobAsync(Guid id, TimeSpan timeout, bool stopAtApproval = false,
        CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        Job job = await GetJobAsync(id, ct: cts.Token) ?? throw NotFound("job", id);
        while (!job.IsFinished && !(stopAtApproval && job.Status == JobStatus.AwaitingApproval))
        {
            job = await GetJobAsync(id, 30, job.Status, cts.Token) ?? throw NotFound("job", id);
        }
        return job;
    }

    /// <summary>The batch, or null; long-poll as for jobs, answering when the jobs' statuses change.</summary>
    public async Task<Batch?> GetBatchAsync(Guid id, int waitSeconds = 0, CancellationToken ct = default)
    {
        string query = waitSeconds > 0 ? $"?wait={Math.Min(waitSeconds, MaxWaitSeconds)}" : "";
        return await SendJsonOrNullAsync<Batch>(Request(HttpMethod.Get, $"api/v1/batches/{id}{query}"), ct);
    }

    /// <summary>Waits until every job of the batch is DONE or FAILED.</summary>
    public async Task<Batch> WaitForBatchAsync(Guid id, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        Batch batch = await GetBatchAsync(id, ct: cts.Token) ?? throw NotFound("batch", id);
        while (!batch.IsFinished)
        {
            batch = await GetBatchAsync(id, 30, cts.Token) ?? throw NotFound("batch", id);
        }
        return batch;
    }

    /// <summary>Writes the signed file of a DONE job to output (409 while not done, 410 when purged).</summary>
    public async Task DownloadResultAsync(Guid id, Stream output, CancellationToken ct = default)
    {
        using var resp = await SendAsync(Request(HttpMethod.Get, $"api/v1/jobs/{id}/result"), ct,
            HttpCompletionOption.ResponseHeadersRead);
        await resp.Content.CopyToAsync(output, ct);
    }

    /// <summary>
    /// Deletes the job and its files, cancelling it if unfinished (its signing token stops working). False if it
    /// does not exist. 409 while it is being signed (retry in a few seconds) or if it shares an approval with other
    /// jobs of its batch (delete the batch).
    /// </summary>
    public Task<bool> DeleteJobAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync($"api/v1/jobs/{id}", ct);

    /// <summary>Deletes the batch and all its jobs; see <see cref="DeleteJobAsync"/>.</summary>
    public Task<bool> DeleteBatchAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync($"api/v1/batches/{id}", ct);

    /// <summary>A new signing token for a job (any job of a batch) awaiting approval; the old one stops working.</summary>
    public async Task<string> RenewApprovalTokenAsync(Guid jobId, CancellationToken ct = default)
    {
        var r = await SendJsonAsync<Dictionary<string, string>>(
            Request(HttpMethod.Post, $"api/v1/jobs/{jobId}/approval-token"), ct);
        return r["token"];
    }

    /// <summary>
    /// Validates a signed document (PDF, XAdES, JAdES, CAdES, ASiC). For a detached signature pass the signed
    /// documents in detached, with the names the signature refers to.
    /// </summary>
    public async Task<ValidationResult> ValidateAsync(UploadFile document,
        IReadOnlyList<UploadFile>? detached = null, ValidateOptions? options = null, CancellationToken ct = default)
    {
        var query = new List<string>();
        if (options?.At is { } at)
        {
            query.Add("at=" + Uri.EscapeDataString(at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")));
        }
        if (options?.Offline == true)
        {
            query.Add("offline=true");
        }
        var req = Request(HttpMethod.Post, "api/v1/validate" + (query.Count > 0 ? "?" + string.Join("&", query) : ""));
        var content = Multipart([document], "document", "application/octet-stream");
        foreach (var d in detached ?? [])
        {
            AddPart(content, d, "detached", "application/octet-stream");
        }
        req.Content = content;
        return await SendJsonAsync<ValidationResult>(req, ct);
    }

    /// <summary>
    /// Validates a signed document and returns the DSS XML report instead of the simplified result.
    /// <paramref name="report"/> is detailed, diagnostic or etsi.
    /// </summary>
    public async Task<ValidationReport> ValidateReportAsync(UploadFile document, string report = "detailed",
        IReadOnlyList<UploadFile>? detached = null, ValidateOptions? options = null, CancellationToken ct = default)
    {
        var query = new List<string> { "report=" + Uri.EscapeDataString(report) };
        if (options?.At is { } at)
        {
            query.Add("at=" + Uri.EscapeDataString(at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")));
        }
        if (options?.Offline == true)
        {
            query.Add("offline=true");
        }

        var req = Request(HttpMethod.Post, "api/v1/validate?" + string.Join("&", query));
        var content = Multipart([document], "document", "application/octet-stream");
        foreach (var d in detached ?? [])
        {
            AddPart(content, d, "detached", "application/octet-stream");
        }
        req.Content = content;

        using var resp = await SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        string contentType = resp.Content.Headers.ContentType?.MediaType ?? "application/xml";
        return new ValidationReport(contentType, body);
    }

    private HttpRequestMessage Request(HttpMethod method, string path, SignOptions? options = null,
        string? idempotencyKey = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add(ApiKeyHeader, _apiKey);
        if (idempotencyKey is not null)
        {
            req.Headers.Add("Idempotency-Key", idempotencyKey);
        }
        if (options is not null)
        {
            AddHeader(req, "Signing-Key", options.SigningKey);
            AddHeader(req, "Signature-Appearance", options.Appearance);
            AddHeader(req, "Expected-Signer", options.ExpectedSigner);
            AddHeader(req, "Tsa-Profile", options.TsaProfile);
            if (!string.IsNullOrWhiteSpace(options.Clause))
            {
                req.Headers.Add("Clause", Convert.ToBase64String(Encoding.UTF8.GetBytes(options.Clause)));
                req.Headers.Add("Clause-Name",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(
                        string.IsNullOrWhiteSpace(options.ClauseName) ? "zaradek.txt" : options.ClauseName)));
                AddHeader(req, "Clause-Mode",
                    string.IsNullOrWhiteSpace(options.ClauseMode) ? "attachment" : options.ClauseMode);
            }
            if (!string.IsNullOrWhiteSpace(options.OnBehalfOf))
            {
                // Base64 so that any UTF-8 name fits in a header.
                req.Headers.Add("On-Behalf-Of", Convert.ToBase64String(Encoding.UTF8.GetBytes(options.OnBehalfOf)));
            }
        }
        return req;
    }

    private static void AddHeader(HttpRequestMessage req, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            req.Headers.Add(name, value);
        }
    }

    private static StreamContent PdfContent(Stream pdf)
    {
        var c = new StreamContent(pdf);
        c.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return c;
    }

    private static MultipartFormDataContent Multipart(IEnumerable<UploadFile> files, string part, string type)
    {
        // File names go out as raw UTF-8 (as browsers send them); the service reads them so.
        var content = new MultipartFormDataContent { HeaderEncodingSelector = (_, _) => Encoding.UTF8 };
        foreach (var f in files)
        {
            AddPart(content, f, part, type);
        }
        return content;
    }

    private static void AddPart(MultipartFormDataContent content, UploadFile file, string part, string type)
    {
        var c = new StreamContent(file.Content);
        c.Headers.ContentType = new MediaTypeHeaderValue(type);
        string name = file.FileName.Replace("\"", "");
        c.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{part}\"; filename=\"{name}\"");
        content.Add(c);
    }

    private async Task<bool> DeleteAsync(string path, CancellationToken ct)
    {
        using var resp = await _http.SendAsync(Request(HttpMethod.Delete, path), ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        await EnsureSuccessAsync(resp, ct);
        return true;
    }

    private async Task<T> SendJsonAsync<T>(HttpRequestMessage req, CancellationToken ct)
    {
        using var resp = await SendAsync(req, ct);
        return await resp.Content.ReadFromJsonAsync<T>(Json, ct)
               ?? throw new SignServiceException((int)resp.StatusCode, "Empty response");
    }

    private async Task<T?> SendJsonOrNullAsync<T>(HttpRequestMessage req, CancellationToken ct) where T : class
    {
        using var resp = await _http.SendAsync(req, ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        await EnsureSuccessAsync(resp, ct);
        return await resp.Content.ReadFromJsonAsync<T>(Json, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var resp = await _http.SendAsync(req, completion, ct);
        try
        {
            await EnsureSuccessAsync(resp, ct);
            return resp;
        }
        catch
        {
            resp.Dispose();
            throw;
        }
    }

    /// <summary>Errors come as plain text, or as {"error": "..."} from the token endpoints.</summary>
    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode)
        {
            return;
        }
        string body = await resp.Content.ReadAsStringAsync(ct);
        string message = body;
        if (body.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e))
                {
                    message = e.GetString() ?? body;
                }
            }
            catch (JsonException)
            {
            }
        }
        throw new SignServiceException((int)resp.StatusCode,
            string.IsNullOrWhiteSpace(message) ? $"HTTP {(int)resp.StatusCode}" : message);
    }

    private static string? Header(HttpResponseMessage resp, string name) =>
        resp.Headers.TryGetValues(name, out var v) ? v.FirstOrDefault() : null;

    private static SignServiceException NotFound(string what, Guid id) => new(404, $"No {what} {id}");
}
