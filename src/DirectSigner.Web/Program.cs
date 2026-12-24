using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using DirectSigner.Web;
using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SignService.Client;

var builder = WebApplication.CreateBuilder(args);

// Optional path prefix when the app is published under a subpath (e.g. /direct-signer).
string rawPathBase = builder.Configuration["PathBase"] ?? "";
string normalizedPathBase = "";
if (!string.IsNullOrWhiteSpace(rawPathBase))
{
    string candidate = "/" + rawPathBase.Trim().Trim('/');
    if (candidate.Length > 1)
    {
        normalizedPathBase = candidate;
    }
}

// A per-path cookie suffix avoids collisions with cookies left behind by the old root URL
// (e.g. a / cookie named DirectSigner.Auth and an old antiforgery cookie).
string cookieSuffix = normalizedPathBase.Length == 0
    ? ""
    : "." + normalizedPathBase.Trim('/').Replace('/', '.');

builder.Services.Configure<SignServiceOptions>(builder.Configuration.GetSection(SignServiceOptions.SectionName));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection(StorageOptions.SectionName));
builder.Services.Configure<SeedAdminOptions>(builder.Configuration.GetSection(SeedAdminOptions.SectionName));

if (!builder.Environment.IsEnvironment("Testing"))
{
    string connStr = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is not set");
    builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connStr));
}

builder.Services.AddIdentity<AppUser, IdentityRole<Guid>>(options =>
{
    options.Password.RequiredLength = 12;
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = false;

    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.AllowedForNewUsers = true;

    options.User.RequireUniqueEmail = false;
})
.AddEntityFrameworkStores<AppDbContext>()
.AddDefaultTokenProviders();

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = "DirectSigner.Antiforgery" + cookieSuffix;
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.Cookie.Name = "DirectSigner.Auth" + cookieSuffix;
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = true;

    options.Events.OnSigningIn = ctx =>
    {
        ctx.Properties.Items["abs_exp"] = DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return Task.CompletedTask;
    };

    options.Events.OnValidatePrincipal = async ctx =>
    {
        if (ctx.Properties.Items.TryGetValue("abs_exp", out string? raw) &&
            long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long absUnix))
        {
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > absUnix)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            }
        }
    };
});

builder.Services.Configure<FormOptions>(options =>
{
    int maxMb = builder.Configuration.GetValue("Storage:MaxFileSizeMb", 50);
    options.MultipartBodyLengthLimit = (long)(maxMb + 2) * 1024 * 1024;
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // ForwardedHeaders:KnownNetworks (e.g. "172.20.0.0/16", comma separated): the reverse proxy's network, whose
    // headers are believed. Without it only a proxy on loopback is (the framework default).
    string? knownNetworks = builder.Configuration["ForwardedHeaders:KnownNetworks"];
    if (!string.IsNullOrWhiteSpace(knownNetworks))
    {
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (string cidr in knownNetworks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var network = Microsoft.AspNetCore.HttpOverrides.IPNetwork.Parse(cidr);
            options.KnownNetworks.Add(network);
            // Kestrel on [::] sees IPv4 peers as IPv4-mapped IPv6 addresses.
            if (network.Prefix.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                options.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(
                    network.Prefix.MapToIPv6(), network.PrefixLength + 96));
            }
        }
    }
});

builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    CultureInfo[] cultures = [new(SharedResource.HungarianCulture), new(SharedResource.EnglishCulture)];
    options.DefaultRequestCulture = new RequestCulture(SharedResource.HungarianCulture);
    options.SupportedCultures = cultures;
    options.SupportedUICultures = cultures;
    // The language switch's cookie first, then the browser's languages.
    options.RequestCultureProviders =
    [
        new CookieRequestCultureProvider { CookieName = CultureCookieName(cookieSuffix) },
        new AcceptLanguageHeaderRequestCultureProvider()
    ];
});

builder.Services.AddMemoryCache();
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(options =>
{
    options.TextEncoderSettings = new TextEncoderSettings(
        UnicodeRanges.BasicLatin,
        UnicodeRanges.Latin1Supplement,
        UnicodeRanges.LatinExtendedA);
});

if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
}
else
{
    string rawRoot = builder.Configuration["Storage:RootPath"] ?? "data/storage";
    string absRoot = Path.IsPathRooted(rawRoot)
        ? rawRoot
        : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, rawRoot));
    string dpDir = Path.Combine(absRoot, "dataprotection-keys");
    Directory.CreateDirectory(dpDir);
    builder.Services.AddDataProtection()
        .SetApplicationName("DirectSigner")
        .PersistKeysToFileSystem(new DirectoryInfo(dpDir));
}

builder.Services.AddHttpClient<SignServiceClient>((sp, http) =>
{
    var opts = sp.GetRequiredService<IOptions<SignServiceOptions>>().Value;
    http.BaseAddress = new Uri(opts.Url.TrimEnd('/') + "/");
    http.Timeout = TimeSpan.FromSeconds(Math.Max(90, opts.HttpTimeoutSeconds));
})
.AddTypedClient((http, sp) =>
{
    var opts = sp.GetRequiredService<IOptions<SignServiceOptions>>().Value;
    return new SignServiceClient(http, opts.ApiKey);
})
.ConfigurePrimaryHttpMessageHandler(SignServiceHandler);

builder.Services.AddHttpClient(ApprovalProxyEndpoint.ProxyClientName, (sp, http) =>
{
    var opts = sp.GetRequiredService<IOptions<SignServiceOptions>>().Value;
    http.BaseAddress = new Uri(opts.Url.TrimEnd('/') + "/");
    http.Timeout = TimeSpan.FromSeconds(Math.Max(90, opts.HttpTimeoutSeconds));
})
.ConfigurePrimaryHttpMessageHandler(SignServiceHandler);

builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<KeyCatalogService>();
builder.Services.AddSingleton<FileStorageService>();
builder.Services.AddSingleton<ApprovalTokenCache>();
builder.Services.AddScoped<SigningOrchestrator>();
builder.Services.AddScoped<MustChangePasswordFilter>();

if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddHostedService<DelayedSigningMonitorService>();
    builder.Services.AddHostedService<RetentionCleanupService>();
}

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("AdminOnly", policy => policy.RequireRole(AppRoles.Admin));
});

builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/Account/Login");
    options.Conventions.AllowAnonymousToPage("/Account/AccessDenied");
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AuthorizeFolder("/Admin", "AdminOnly");
    options.Conventions.AddFolderApplicationModelConvention("/", model =>
    {
        model.Filters.Add(new Microsoft.AspNetCore.Mvc.ServiceFilterAttribute(typeof(MustChangePasswordFilter)));
    });
})
.AddViewLocalization()
.AddDataAnnotationsLocalization(options =>
    options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(SharedResource)));

var app = builder.Build();

await DatabaseSeeder.SeedAsync(app.Services);

app.UseForwardedHeaders();

// Caddy keeps the prefix and this middleware strips it for routing and link generation.
if (normalizedPathBase.Length > 0)
{
    app.UsePathBase(normalizedPathBase);
}

if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

var staticContentTypes = new FileExtensionContentTypeProvider();
staticContentTypes.Mappings[".exe"] = "application/octet-stream";
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = staticContentTypes });
app.UseRequestLocalization();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

// Language switch: /Language/en?returnUrl=/History. Anonymous, so the login page can switch too.
app.MapGet("/Language/{culture}", (string culture, string? returnUrl, HttpContext ctx) =>
{
    if (culture is SharedResource.HungarianCulture or SharedResource.EnglishCulture)
    {
        ctx.Response.Cookies.Append(
            CultureCookieName(cookieSuffix),
            CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture)),
            new CookieOptions
            {
                Path = ctx.Request.PathBase.HasValue ? ctx.Request.PathBase.Value : "/",
                Expires = DateTimeOffset.UtcNow.AddYears(1),
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                IsEssential = true
            });
    }
    bool local = returnUrl is ['/', ..] && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\");
    string target = local ? returnUrl! : "/";
    return Results.LocalRedirect(ctx.Request.PathBase + target);
}).AllowAnonymous();

app.MapApprovalProxy();
app.MapDirectSignerApis();
app.MapRazorPages();

app.Run();

// SignService:TrustCertificatePath: the sign-service's own (self-signed) TLS certificate, when the system does not
// trust it.
static HttpMessageHandler SignServiceHandler(IServiceProvider sp)
{
    string? trust = sp.GetRequiredService<IOptions<SignServiceOptions>>().Value.TrustCertificatePath;
    return string.IsNullOrWhiteSpace(trust) ? new SocketsHttpHandler() : TrustedCertificate.CreateHandler(trust);
}

static string CultureCookieName(string suffix) => "DirectSigner.Culture" + suffix;

public partial class Program;
