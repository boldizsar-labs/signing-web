using DirectSigner.Web;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using MSOptions = Microsoft.Extensions.Options.Options;

namespace DirectSigner.Tests;

internal static class TestLocalizer
{
    // Same setup as the web app, so tests see the real resource lookup.
    public static readonly IStringLocalizer<SharedResource> Instance =
        new StringLocalizer<SharedResource>(new ResourceManagerStringLocalizerFactory(
            MSOptions.Create(new LocalizationOptions { ResourcesPath = "Resources" }), NullLoggerFactory.Instance));
}
