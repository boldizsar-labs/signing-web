using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Account;

public sealed class ChangePasswordModel(
    UserManager<AppUser> userManager,
    SignInManager<AppUser> signInManager,
    AuditService audit,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool IsForced { get; set; }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "A jelenlegi jelszó megadása kötelező.")]
        [DataType(DataType.Password)]
        [Display(Name = "Jelenlegi jelszó")]
        public string CurrentPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "Az új jelszó megadása kötelező.")]
        [MinLength(12, ErrorMessage = "Az új jelszónak legalább 12 karakter hosszúnak kell lennie.")]
        [DataType(DataType.Password)]
        [Display(Name = "Új jelszó (min. 12 karakter)")]
        public string NewPassword { get; set; } = string.Empty;

        [Required(ErrorMessage = "A jelszó megerősítése kötelező.")]
        [Compare(nameof(NewPassword), ErrorMessage = "A két jelszó nem egyezik.")]
        [DataType(DataType.Password)]
        [Display(Name = "Új jelszó megerősítése")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }
        IsForced = user.MustChangePassword;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user is null)
        {
            return RedirectToPage("/Account/Login");
        }

        IsForced = user.MustChangePassword;
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await userManager.ChangePasswordAsync(user, Input.CurrentPassword, Input.NewPassword);
        if (!result.Succeeded)
        {
            foreach (var err in result.Errors)
            {
                ModelState.AddModelError(string.Empty, TranslateIdentityError(err));
            }
            return Page();
        }

        user.MustChangePassword = false;
        user.UpdatedAt = DateTimeOffset.UtcNow;
        await userManager.UpdateAsync(user);
        await signInManager.RefreshSignInAsync(user);

        await audit.LogAsync(
            AuditEvents.PasswordChanged,
            user.Id,
            user.UserName,
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString());

        TempData["StatusMessage"] = localizer["A jelszó sikeresen módosítva."].Value;
        return LocalRedirect(Url.Content("~/"));
    }

    private string TranslateIdentityError(IdentityError err) => err.Code switch
    {
        "PasswordMismatch" => localizer["A jelenlegi jelszó hibás."],
        "PasswordTooShort" => localizer["A jelszónak legalább 12 karakter hosszúnak kell lennie."],
        "PasswordRequiresDigit" => localizer["A jelszónak tartalmaznia kell legalább egy számjegyet."],
        "PasswordRequiresLower" => localizer["A jelszónak tartalmaznia kell legalább egy kisbetűt."],
        "PasswordRequiresUpper" => localizer["A jelszónak tartalmaznia kell legalább egy nagybetűt."],
        _ => err.Description
    };
}
