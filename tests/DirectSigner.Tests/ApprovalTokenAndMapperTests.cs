using DirectSigner.Web.Services;
using Microsoft.Extensions.Caching.Memory;

namespace DirectSigner.Tests;

public sealed class ApprovalTokenAndMapperTests
{
    [Fact]
    public void ApprovalTokenCache_ScopesByUserAndSubmission_AndRemovesCleanly()
    {
        using var mc = new MemoryCache(new MemoryCacheOptions());
        var cache = new ApprovalTokenCache(mc);
        var u1 = Guid.NewGuid();
        var u2 = Guid.NewGuid();
        var sub = Guid.NewGuid();

        cache.Set(u1, sub, "secret-token-123");

        Assert.Equal("secret-token-123", cache.Get(u1, sub));
        Assert.Null(cache.Get(u2, sub));

        cache.Remove(u1, sub);
        Assert.Null(cache.Get(u1, sub));
    }

    [Theory]
    // Messages as the sign-service writes them.
    [InlineData("Approval failed: Rejected by the user: Declined in the local signing program", FailureReasonKind.Rejected)]
    [InlineData("Not approved within 300 s", FailureReasonKind.Expired)]
    [InlineData("No certificate chosen within 300 s", FailureReasonKind.Expired)]
    [InlineData("Unexpected signer: the certificate (CN=x) does not match serialNumber:1", FailureReasonKind.WrongSigner)]
    [InlineData("Internal failure", FailureReasonKind.Generic)]
    // A class name with "Signer" in it is no signer mismatch.
    [InlineData("hu.gb.sign.signing.FormatDocumentSigner$BadDocumentsException: Duplicate document name: a.xml", FailureReasonKind.Generic)]
    public void SigningErrorMapper_MapsExpectedCategories(string remoteError, FailureReasonKind expectedKind)
    {
        var (kind, message) = SigningErrorMapper.Map(remoteError, TestLocalizer.Instance);
        Assert.Equal(expectedKind, kind);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }
}
