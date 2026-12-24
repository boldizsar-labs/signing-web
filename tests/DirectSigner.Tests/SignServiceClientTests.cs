using System.Net;
using System.Text;
using SignService.Client;

namespace DirectSigner.Tests;

public sealed class SignServiceClientTests
{
    [Fact]
    public async Task ValidateReportAsync_RequestsDetailedReportAndReturnsXml()
    {
        var handler = new CapturingHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sign.local/") };
        var client = new SignServiceClient(http, "api-key");
        using var stream = new MemoryStream("%PDF-1.7"u8.ToArray());

        ValidationReport result = await client.ValidateReportAsync(
            new UploadFile("signed.pdf", stream), "detailed");

        Assert.Equal("/api/v1/validate?report=detailed", handler.PathAndQuery);
        Assert.Equal("api-key", handler.ApiKey);
        Assert.Equal("application/xml", result.ContentType);
        Assert.Equal("<report/>", result.Body);
    }

    [Fact]
    public async Task SubmitPdfExtendAsync_PostsPdfAndReturnsJob()
    {
        var handler = new ExtendHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://sign.local/") };
        var client = new SignServiceClient(http, "api-key");
        using var stream = new MemoryStream("%PDF-1.7"u8.ToArray());

        Job job = await client.SubmitPdfExtendAsync(stream, "b-lta", "idem-1");

        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("/api/v1/jobs/pades/b-lta/extend", handler.PathAndQuery);
        Assert.Equal("idem-1", handler.IdempotencyKey);
        Assert.Equal("application/pdf", handler.ContentType);
        Assert.StartsWith("%PDF-", handler.Body);
        Assert.Equal(JobStatus.Queued, job.Status);
    }

    private sealed class ExtendHandler : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public string? PathAndQuery { get; private set; }
        public string? IdempotencyKey { get; private set; }
        public string? ContentType { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Method = request.Method;
            PathAndQuery = request.RequestUri?.PathAndQuery;
            IdempotencyKey = request.Headers.TryGetValues("Idempotency-Key", out var values)
                ? values.FirstOrDefault()
                : null;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.Accepted)
            {
                Content = new StringContent(
                    """{"id":"11111111-1111-1111-1111-111111111111","status":"QUEUED","level":"PAdES_BASELINE_LTA","attempts":0,"createdAt":"2026-12-13T16:00:00Z"}""",
                    Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string? PathAndQuery { get; private set; }
        public string? ApiKey { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            PathAndQuery = request.RequestUri?.PathAndQuery;
            ApiKey = request.Headers.TryGetValues(SignServiceClient.ApiKeyHeader, out var values)
                ? values.FirstOrDefault()
                : null;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<report/>", Encoding.UTF8, "application/xml")
            });
        }
    }
}
