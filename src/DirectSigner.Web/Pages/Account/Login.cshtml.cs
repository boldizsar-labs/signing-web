using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Account;

[AllowAnonymous]
public sealed class LoginModel(
    SignInManager<AppUser> signInManager,
    UserManager<AppUser> userManager,
    AuditService audit,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public string? ErrorMessage { get; set; }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "A felhasználónév megadása kötelező.")]
        [Display(Name = "Felhasználónév")]
        public string UserName { get; set; } = string.Empty;

        [Required(ErrorMessage = "A jelszó megadása kötelező.")]
        [DataType(DataType.Password)]
        [Display(Name = "Jelszó")]
        public string Password { get; set; } = string.Empty;
    }

    public IActionResult OnGet()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(Url.Content("~/"));
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        string? ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        string userName = Input.UserName.Trim();
        var user = await userManager.FindByNameAsync(userName);

        if (user is not null && !user.IsActive)
        {
            ErrorMessage = localizer["A felhasználói fiók le van tiltva."];
            await audit.LogAsync(AuditEvents.LoginFailed, user.Id, user.UserName, "Disabled account", ipAddress: ip);
            return Page();
        }

        var result = await signInManager.PasswordSignInAsync(userName, Input.Password, isPersistent: false, lockoutOnFailure: true);

        if (result.Succeeded)
        {
            await audit.LogAsync(AuditEvents.LoginSuccess, user?.Id, userName, ipAddress: ip);
            if (user?.MustChangePassword == true)
            {
                return RedirectToPage("/Account/ChangePassword");
            }
            if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }
            return LocalRedirect(Url.Content("~/"));
        }

        if (result.IsLockedOut)
        {
            ErrorMessage = localizer["Túl sok sikertelen próbálkozás miatt a fiók 15 percre zárolva lett."];
            await audit.LogAsync(AuditEvents.UserLockedOut, user?.Id, userName, ipAddress: ip);
            return Page();
        }

        await audit.LogAsync(AuditEvents.LoginFailed, user?.Id, userName, ipAddress: ip);
        ErrorMessage = localizer["Hibás felhasználónév vagy jelszó."];
        return Page();
    }
}
