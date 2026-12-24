using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using SignService.Client;

namespace DirectSigner.Web.Services;

public enum FailureReasonKind
{
    Generic,
    Rejected,
    Expired,
    WrongSigner
}

public static class SigningErrorMapper
{
    private static readonly Regex Rejected = new(@"\b(rejected|declined|cancell?ed)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Expired =
        new(@"\b(not approved within|no certificate chosen within|not signed within|expired)\b", RegexOptions.IgnoreCase);
    private static readonly Regex WrongSigner =
        new(@"\b(unexpected signer|issuer is not allowed)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// The message the user sees for a failed action. Only <see cref="UserErrorException"/> carries its own text;
    /// anything unexpected is logged and shown as a generic error, so internal details stay on the server.
    /// </summary>
    public static string Describe(Exception ex, IStringLocalizer localizer, ILogger logger) => ex switch
    {
        UserErrorException => ex.Message,
        SignServiceException => localizer["A hitelesítő szolgáltatás hibát adott: {0}", ex.Message],
        HttpRequestException => localizer["A hitelesítő szolgáltatás nem érhető el."],
        TaskCanceledException => localizer["A hitelesítő szolgáltatás nem válaszolt időben."],
        // Two requests started the same draft: the unique idempotency key stopped the second one.
        DbUpdateException => localizer["Ez a menet már elindításra került."],
        _ => Unexpected(ex, localizer, logger)
    };

    private static string Unexpected(Exception ex, IStringLocalizer localizer, ILogger logger)
    {
        logger.LogError(ex, "Unexpected error in a user action");
        return localizer["Váratlan hiba történt. A részletek a szerver naplójában vannak."];
    }

    public static (FailureReasonKind Kind, string Message) Map(string? remoteError, IStringLocalizer localizer)
    {
        if (string.IsNullOrWhiteSpace(remoteError))
        {
            return (FailureReasonKind.Generic, localizer["A hitelesítés sikertelen volt."]);
        }

        // The sign-service's own wording (ApprovalWatcher, ClientGateway, ExpectedSigner). Whole phrases, so that
        // e.g. a class name containing "Signer" in a technical error is not taken for a wrong certificate.
        if (Rejected.IsMatch(remoteError))
        {
            return (FailureReasonKind.Rejected, localizer["A jóváhagyás elutasítva a helyi aláíró programban."]);
        }

        if (Expired.IsMatch(remoteError))
        {
            return (FailureReasonKind.Expired, localizer["A jóváhagyási időkorlát lejárt. A folyamat újraindítható."]);
        }

        if (WrongSigner.IsMatch(remoteError))
        {
            return (FailureReasonKind.WrongSigner,
                localizer["Nem a felhasználóhoz rögzített tanúsítvánnyal történt az aláírási kísérlet."]);
        }

        return (FailureReasonKind.Generic, localizer["Hitelesítési hiba: {0}", remoteError]);
    }
}
