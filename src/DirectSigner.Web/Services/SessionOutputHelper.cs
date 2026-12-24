using DirectSigner.Web.Data;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Services;

public sealed record OutputEntryView(
    Guid RepresentativeDocumentId,
    string OutputFileName,
    List<string> SourceFileNames,
    DocumentStatus Status,
    string? ErrorMessage,
    string? OutputSha256,
    bool CanDownload);

public static class SessionOutputHelper
{
    /// <summary>
    /// Groups documents that share a single ASiC-E container output into one downloadable entry
    /// while preserving individual PDFs and per-file ASiC-E containers.
    /// </summary>
    public static List<OutputEntryView> BuildOutputEntries(SigningSession session)
    {
        var entries = new List<OutputEntryView>();
        var groupedBySubmission = session.Documents
            .OrderBy(d => d.CreatedAt)
            .GroupBy(d => new { d.SubmissionId, d.RemoteJobId, IsSingleAsic = !d.IsPdf && session.AsicGrouping == AsicGrouping.SingleContainer });

        foreach (var group in groupedBySubmission)
        {
            var first = group.First();
            string outName = first.OutputFileName ?? first.OriginalFileName;
            bool hasFile = first.Status == DocumentStatus.Done &&
                           !string.IsNullOrWhiteSpace(first.StoredOutputPath) &&
                           File.Exists(first.StoredOutputPath);

            entries.Add(new OutputEntryView(
                first.Id,
                outName,
                group.Select(g => g.OriginalFileName).ToList(),
                first.Status,
                first.ErrorMessage,
                first.OutputSha256,
                hasFile));
        }

        return entries;
    }

    /// <summary>
    /// What the session signed with, in the UI language. Only a stamp has a stored name (set by an admin);
    /// sessions stored earlier with a Hungarian label for the other cases are recognised by their kind.
    /// </summary>
    public static string FormatSigningName(SigningSession session, IStringLocalizer localizer)
    {
        if (session.Operation == SessionOperation.Extend)
        {
            return localizer["Kiterjesztés"];
        }
        if (session.Mode == SigningMode.Personal)
        {
            return session.IsTestSession ? localizer["Személyes aláírás (Próba)"] : localizer["Személyes aláírás"];
        }
        return session.SigningDisplayName ?? session.SigningKeyName;
    }

    public static string FormatSessionStatus(SessionStatus status, IStringLocalizer localizer) => status switch
    {
        SessionStatus.Draft => localizer["Piszkozat"],
        SessionStatus.InProgress => localizer["Feldolgozás alatt"],
        SessionStatus.AwaitingApproval => localizer["Helyi aláírásra vár"],
        SessionStatus.DelayedQueued => localizer["Háttérben várakozik"],
        SessionStatus.Completed => localizer["Sikeres"],
        SessionStatus.PartiallyCompleted => localizer["Részleges siker"],
        SessionStatus.Failed => localizer["Sikertelen"],
        SessionStatus.Cancelled => localizer["Megszakítva"],
        _ => status.ToString()
    };

    public static string FormatRemainingTime(DateTimeOffset? expiresAt, IStringLocalizer localizer)
    {
        if (!expiresAt.HasValue)
        {
            return "—";
        }
        var remaining = expiresAt.Value - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return localizer["Lejárt"];
        }
        int hours = (int)remaining.TotalHours;
        int minutes = remaining.Minutes;
        return hours > 0 ? localizer["{0} óra {1} perc", hours, minutes] : localizer["{0} perc", minutes];
    }
}
