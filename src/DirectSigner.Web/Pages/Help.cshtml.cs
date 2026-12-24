using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages;

public sealed class HelpModel(
    UserManager<AppUser> userManager,
    SettingsService settingsService,
    SigningOrchestrator orchestrator,
    IStringLocalizer<SharedResource> localizer,
    ILogger<HelpModel> logger) : PageModel
{
    public SystemSettings Settings { get; private set; } = default!;
    public bool CanPersonalSign { get; private set; }
    public string? ExpectedSigner { get; private set; }
    public string? ErrorMessage { get; set; }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        var user = await userManager.GetUserAsync(User);
        Settings = await settingsService.GetAsync(ct);
        CanPersonalSign = user is not null && user.PersonalSigningEnabled && !string.IsNullOrWhiteSpace(user.ExpectedSignerIdentifier);
        ExpectedSigner = user?.ExpectedSignerIdentifier;
    }

    public async Task<IActionResult> OnPostTestSignAsync(CancellationToken ct = default)
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        Settings = await settingsService.GetAsync(ct);
        CanPersonalSign = user.PersonalSigningEnabled && !string.IsNullOrWhiteSpace(user.ExpectedSignerIdentifier);
        ExpectedSigner = user.ExpectedSignerIdentifier;

        try
        {
            var testSession = await orchestrator.StartTestSigningAsync(user, HttpContext.Connection.RemoteIpAddress?.ToString(), ct);
            return RedirectToPage("/Sessions/Wait", new { id = testSession.Id });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            ErrorMessage = SigningErrorMapper.Describe(ex, localizer, logger);
            return Page();
        }
    }
}
