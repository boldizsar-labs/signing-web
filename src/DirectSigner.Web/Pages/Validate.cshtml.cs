using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Options;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Options;
using SignService.Client;
using ValidationResult = SignService.Client.ValidationResult;

namespace DirectSigner.Web.Pages;

public sealed class ValidateModel(
    SignServiceClient signClient,
    IOptions<StorageOptions> storage,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    [BindProperty]
    [Display(Name = "Ellenőrizendő dokumentum")]
    public IFormFile? Document { get; set; }

    [BindProperty]
    [Display(Name = "Eredmény típusa")]
    public string Mode { get; set; } = "simple";

    public ValidationResult? SimpleResult { get; private set; }
    public string? ReportXml { get; private set; }
    public string? ErrorMessage { get; set; }
    public int MaxFileSizeMb => storage.Value.MaxFileSizeMb;

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (Document is null || Document.Length == 0)
        {
            ErrorMessage = localizer["Válasszon ki egy ellenőrizendő fájlt."];
            return Page();
        }

        if (Document.Length > (long)MaxFileSizeMb * 1024 * 1024)
        {
            ErrorMessage = localizer["A fájl legfeljebb {0} MB lehet.", MaxFileSizeMb];
            return Page();
        }

        await using var stream = Document.OpenReadStream();
        var file = new UploadFile(Document.FileName, stream);
        try
        {
            if (string.Equals(Mode, "report", StringComparison.Ordinal))
            {
                ValidationReport report = await signClient.ValidateReportAsync(file, "detailed", ct: ct);
                ReportXml = report.Body;
            }
            else
            {
                SimpleResult = await signClient.ValidateAsync(file, ct: ct);
            }
        }
        catch (SignServiceException e)
        {
            ErrorMessage = localizer["A hitelesítő szolgáltatás hibát adott: {0}", e.Message];
        }
        catch (HttpRequestException)
        {
            ErrorMessage = localizer["A hitelesítő szolgáltatás nem érhető el."];
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            ErrorMessage = localizer["Az ellenőrzés időtúllépés miatt megszakadt."];
        }

        return Page();
    }

    public static string BadgeClass(string? indication) => indication switch
    {
        "TOTAL_PASSED" => "ds-badge-green",
        "TOTAL_FAILED" => "ds-badge-red",
        _ => "ds-badge-amber"
    };

    public static string AlertClass(string? indication) => indication switch
    {
        "TOTAL_PASSED" => "ds-alert-success",
        "TOTAL_FAILED" => "ds-alert-danger",
        _ => "ds-alert-warning"
    };
}
