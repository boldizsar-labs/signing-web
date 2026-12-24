using DirectSigner.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DirectSigner.Web.Services;

/// <summary>
/// Enforces active status and mandatory temporary-password change on every Razor Page
/// except login, logout, and the password-change page itself.
/// </summary>
public sealed class MustChangePasswordFilter(
    UserManager<AppUser> userManager,
    SignInManager<AppUser> signInManager) : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        var userPrincipal = context.HttpContext.User;
        if (userPrincipal.Identity?.IsAuthenticated == true)
        {
            string? path = context.HttpContext.Request.Path.Value;
            bool isAllowedAuthPath = path is not null &&
                (path.StartsWith("/Account/ChangePassword", StringComparison.OrdinalIgnoreCase) ||
                 path.StartsWith("/Account/Logout", StringComparison.OrdinalIgnoreCase) ||
                 path.StartsWith("/Account/Login", StringComparison.OrdinalIgnoreCase));

            var user = await userManager.GetUserAsync(userPrincipal);
            if (user is null || !user.IsActive)
            {
                await signInManager.SignOutAsync();
                context.Result = new RedirectToPageResult("/Account/Login");
                return;
            }

            if (user.MustChangePassword && !isAllowedAuthPath)
            {
                context.Result = new RedirectToPageResult("/Account/ChangePassword");
                return;
            }
        }

        await next();
    }
}
