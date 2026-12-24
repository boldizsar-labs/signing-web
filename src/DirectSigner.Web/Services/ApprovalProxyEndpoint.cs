using System.Net.Http.Headers;
using DirectSigner.Web.Options;
using Microsoft.Extensions.Options;

namespace DirectSigner.Web.Services;

/// <summary>
/// Forwards ONLY /api/v1/approval and /api/v1/approval/{**rest} (GET and POST) to sign-service,
/// preserving Sign-Token and setting X-Forwarded-For so the local signer program only needs access to the web app.
/// </summary>
public static class ApprovalProxyEndpoint
{
    public const string ProxyClientName = "SignServiceApprovalProxy";

    public static IEndpointRouteBuilder MapApprovalProxy(this IEndpointRouteBuilder app)
    {
        app.MapMethods("/api/v1/approval", ["GET", "POST"], ForwardAsync).AllowAnonymous();
        app.MapMethods("/api/v1/approval/{**rest}", ["GET", "POST"], ForwardAsync).AllowAnonymous();
        return app;
    }

    private static async Task ForwardAsync(
        HttpContext context,
        IHttpClientFactory httpClientFactory,
        IOptions<SignServiceOptions> options)
    {
        var baseUrl = new Uri(options.Value.Url.TrimEnd('/') + "/");
        string relativePath = context.Request.Path.Value?.TrimStart('/') ?? "api/v1/approval";
        var targetUri = new Uri(baseUrl, relativePath + context.Request.QueryString.Value);

        using var upstreamReq = new HttpRequestMessage(new HttpMethod(context.Request.Method), targetUri);

        if (context.Request.Headers.TryGetValue("Sign-Token", out var signToken))
        {
            upstreamReq.Headers.TryAddWithoutValidation("Sign-Token", signToken.ToArray());
        }

        var remote = context.Connection.RemoteIpAddress;
        string? clientIp = (remote is { IsIPv4MappedToIPv6: true } ? remote.MapToIPv4() : remote)?.ToString();
        if (!string.IsNullOrWhiteSpace(clientIp))
        {
            if (context.Request.Headers.TryGetValue("X-Forwarded-For", out var existing) && !string.IsNullOrWhiteSpace(existing.ToString()))
            {
                upstreamReq.Headers.TryAddWithoutValidation("X-Forwarded-For", $"{existing}, {clientIp}");
            }
            else
            {
                upstreamReq.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);
            }
        }

        if (HttpMethods.IsPost(context.Request.Method))
        {
            var streamContent = new StreamContent(context.Request.Body);
            if (!string.IsNullOrWhiteSpace(context.Request.ContentType) &&
                MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var mediaType))
            {
                streamContent.Headers.ContentType = mediaType;
            }
            upstreamReq.Content = streamContent;
        }

        var client = httpClientFactory.CreateClient(ProxyClientName);
        using var upstreamResp = await client.SendAsync(upstreamReq, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);

        context.Response.StatusCode = (int)upstreamResp.StatusCode;
        foreach (var header in upstreamResp.Headers)
        {
            if (!header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers[header.Key] = header.Value.ToArray();
            }
        }
        foreach (var header in upstreamResp.Content.Headers)
        {
            context.Response.Headers[header.Key] = header.Value.ToArray();
        }
        context.Response.Headers.Remove("transfer-encoding");

        await upstreamResp.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
}
