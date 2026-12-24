using System.ComponentModel.DataAnnotations;
using DirectSigner.Web.Data;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;

namespace DirectSigner.Web.Pages.Admin;

public sealed class UsersModel(
    UserManager<AppUser> userManager,
    AppDbContext db,
    AuditService audit,
    IStringLocalizer<SharedResource> localizer) : PageModel
{
    public sealed record UserRow(
        Guid Id,
        string UserName,
        string FullName,
        bool IsActive,
        bool MustChangePassword,
        bool PersonalSigningEnabled,
        string? ExpectedSignerIdentifier,
        string Role,
        int AllowedStampsCount);

    public List<UserRow> Users { get; private set; } = [];

    [BindProperty]
    public CreateUserInput NewUser { get; set; } = new();

    public sealed class CreateUserInput
    {
        [Required(ErrorMessage = "A felhasználónév kötelező.")]
        [Display(Name = "Felhasználónév")]
        public string UserName { get; set; } = string.Empty;

        [Required(ErrorMessage = "A teljes név kötelező.")]
        [Display(Name = "Teljes név")]
        public string FullName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Az ideiglenes jelszó kötelező.")]
        [MinLength(12, ErrorMessage = "Az ideiglenes jelszónak legalább 12 karakter hosszúnak kell lennie.")]
        [Display(Name = "Ideiglenes jelszó")]
        public string TemporaryPassword { get; set; } = string.Empty;

        [Display(Name = "Szerepkör")]
        public string Role { get; set; } = AppRoles.User;
    }

    public async Task OnGetAsync(CancellationToken ct = default)
    {
        await LoadUsersAsync(ct);
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken ct = default)
    {
        if (!ModelState.IsValid)
        {
            await LoadUsersAsync(ct);
            return Page();
        }

        string normalizedRole = NewUser.Role == AppRoles.Admin ? AppRoles.Admin : AppRoles.User;
        var user = new AppUser
        {
            UserName = NewUser.UserName.Trim(),
            FullName = NewUser.FullName.Trim(),
            IsActive = true,
            MustChangePassword = true,
            EmailConfirmed = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        var result = await userManager.CreateAsync(user, NewUser.TemporaryPassword);
        if (!result.Succeeded)
        {
            foreach (var err in result.Errors)
            {
                ModelState.AddModelError(string.Empty, err.Description);
            }
            await LoadUsersAsync(ct);
            return Page();
        }

        await userManager.AddToRoleAsync(user, normalizedRole);
        await audit.LogAsync(
            AuditEvents.AdminUserChanged,
            user.Id,
            User.Identity?.Name,
            $"New user: {user.UserName} ({normalizedRole})",
            ipAddress: HttpContext.Connection.RemoteIpAddress?.ToString(),
            ct: ct);

        TempData["StatusMessage"] =
            localizer["A felhasználó ({0}) létrejött. Első belépéskor jelszócsere szükséges.", user.UserName].Value;
        return RedirectToPage("/Admin/EditUser", new { id = user.Id });
    }

    private async Task LoadUsersAsync(CancellationToken ct)
    {
        var allUsers = await db.Users
            .Include(u => u.AllowedStamps)
            .OrderBy(u => u.UserName)
            .ToListAsync(ct);

        Users = new List<UserRow>(allUsers.Count);
        foreach (var u in allUsers)
        {
            var roles = await userManager.GetRolesAsync(u);
            Users.Add(new UserRow(
                u.Id,
                u.UserName ?? "",
                u.FullName,
                u.IsActive,
                u.MustChangePassword,
                u.PersonalSigningEnabled,
                u.ExpectedSignerIdentifier,
                roles.Contains(AppRoles.Admin) ? AppRoles.Admin : AppRoles.User,
                u.AllowedStamps.Count));
        }
    }
}
