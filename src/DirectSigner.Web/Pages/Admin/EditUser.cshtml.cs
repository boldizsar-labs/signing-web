using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Admin;

public sealed class EditUserModel(
    UserManager<AppUser> userManager,
    AppDbContext db,
    KeyCatalogService keyCatalog,
    SettingsService settingsService,
    AuditService audit,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public AppUser TargetUser { get; private set; } = default!;
    public IReadOnlyList<StampDisplayItem> AllStamps { get; private set; } = [];

    [BindProperty]
    public EditInput Input { get; set; } = new();

    [BindProperty]
    public List<string> SelectedStamps { get; set; } = [];

    [BindProperty]
    public string? NewTemporaryPassword { get; set; }

    public sealed class EditInput
    {
        [Required(ErrorMessage = "A teljes név kötelező.")]
        [Display(Name = "Teljes név")]
        public string FullName { get; set; } = string.Empty;

        [Display(Name = "Aktív fiók")]
        public bool IsActive { get; set; } = true;

        [Display(Name = "Szerepkör")]
        public string Role { get; set; } = AppRoles.User;

        [Display(Name = "Személyes aláírás engedélyezése")]
        public bool PersonalSigningEnabled { get; set; }

        [Display(Name = "Várt aláíró azonosító (serialNumber:... vagy sha256:...)")]
        public string? ExpectedSignerIdentifier { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken ct = default)
    {
        var user = await db.Users.Include(u => u.AllowedStamps).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return RedirectToPage("/Admin/Users");
        }

        TargetUser = user;
        var roles = await userManager.GetRolesAsync(user);
        Input = new EditInput
        {
            FullName = user.FullName,
            IsActive = user.IsActive,
            Role = roles.Contains(AppRoles.Admin) ? AppRoles.Admin : AppRoles.User,
            PersonalSigningEnabled = user.PersonalSigningEnabled,
            ExpectedSignerIdentifier = user.ExpectedSignerIdentifier
        };
        SelectedStamps = user.AllowedStamps.Select(s => s.SigningKeyName).ToList();

        var settings = await settingsService.GetAsync(ct);
        AllStamps = (await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct)).Stamps;
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(Guid id, CancellationToken ct = default)
    {
        var user = await db.Users.Include(u => u.AllowedStamps).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return RedirectToPage("/Admin/Users");
        }

        TargetUser = user;
        var settings = await settingsService.GetAsync(ct);
        AllStamps = (await keyCatalog.GetCatalogAsync(settings.ExpiringWarningDays, ct)).Stamps;

        string? signerId = string.IsNullOrWhiteSpace(Input.ExpectedSignerIdentifier)
            ? null
            : Input.ExpectedSignerIdentifier.Trim();

        if (signerId is not null &&
            !signerId.StartsWith("serialNumber:", StringComparison.Ordinal) &&
            !signerId.StartsWith("sha256:", StringComparison.Ordinal))
        {
            ModelState.AddModelError("Input.ExpectedSignerIdentifier", localizer["Az azonosítónak 'serialNumber:' vagy 'sha256:' előtaggal kell kezdődnie."]);
        }

        if (Input.PersonalSigningEnabled && string.IsNullOrWhiteSpace(signerId))
        {
            ModelState.AddModelError("Input.ExpectedSignerIdentifier", localizer["Személyes aláíráshoz a várt aláíró azonosítója kötelező."]);
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        user.FullName = Input.FullName.Trim();
        user.IsActive = Input.IsActive;
        user.PersonalSigningEnabled = Input.PersonalSigningEnabled;
        user.ExpectedSignerIdentifier = signerId;
        user.UpdatedAt = DateTimeOffset.UtcNow;

        await userManager.UpdateAsync(user);

        string targetRole = Input.Role == AppRoles.Admin ? AppRoles.Admin : AppRoles.User;
        var currentRoles = await userManager.GetRolesAsync(user);
        if (!currentRoles.Contains(targetRole))
        {
            await userManager.RemoveFromRolesAsync(user, currentRoles);
            await userManager.AddToRoleAsync(user, targetRole);
        }

        user.AllowedStamps.Clear();
        foreach (string key in SelectedStamps.Distinct(StringComparer.Ordinal))
        {
            user.AllowedStamps.Add(new UserAllowedStamp
            {
                UserId = user.Id,
                SigningKeyName = key
            });
        }
        await db.SaveChangesAsync(ct);

        await audit.LogAsync(
            AuditEvents.AdminUserChanged,
            user.Id,
            User.Identity?.Name,
            $"User changed: {user.UserName} (Active={user.IsActive}, Role={targetRole}, Seals={user.AllowedStamps.Count})",
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
            ct: ct);

        TempData["StatusMessage"] = localizer["A felhasználó adatai mentve."].Value;
        return RedirectToPage("/Admin/Users");
    }

    public async Task<IActionResult> OnPostResetPasswordAsync(Guid id, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null)
        {
            return RedirectToPage("/Admin/Users");
        }

        if (string.IsNullOrWhiteSpace(NewTemporaryPassword) || NewTemporaryPassword.Length < 12)
        {
            TempData["ErrorMessage"] = localizer["Az új ideiglenes jelszónak legalább 12 karakter hosszúnak kell lennie."].Value;
            return RedirectToPage(new { id });
        }

        string resetToken = await userManager.GeneratePasswordResetTokenAsync(user);
        var result = await userManager.ResetPasswordAsync(user, resetToken, NewTemporaryPassword);
        if (!result.Succeeded)
        {
            TempData["ErrorMessage"] = string.Join(" ", result.Errors.Select(e => e.Description));
            return RedirectToPage(new { id });
        }

        user.MustChangePassword = true;
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        user.UpdatedAt = DateTimeOffset.UtcNow;
        await userManager.UpdateAsync(user);

        await audit.LogAsync(
            AuditEvents.AdminUserChanged,
            user.Id,
            User.Identity?.Name,
            $"Password reset: {user.UserName}",
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
            ct: ct);

        TempData["StatusMessage"] =
            localizer["Új ideiglenes jelszó beállítva {0} számára (következő belépéskor kötelező csere).", user.UserName ?? ""].Value;
        return RedirectToPage(new { id });
    }
}
