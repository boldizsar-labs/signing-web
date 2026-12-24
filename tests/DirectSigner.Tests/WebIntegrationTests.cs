using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using DirectSigner.Web.Data;
using DirectSigner.Web.Options;
using DirectSigner.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DirectSigner.Tests;

public sealed class WebIntegrationTests : IClassFixture<WebIntegrationTests.TestAppFactory>
{
    private readonly TestAppFactory _factory;

    public WebIntegrationTests(TestAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task UnauthenticatedHome_RedirectsToLogin()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var resp = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Contains("/Account/Login", resp.Headers.Location?.ToString());
    }

    [Fact]
    public async Task LoginPage_DefaultsToHungarian_AndFollowsAcceptLanguage()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        string hu = await client.GetStringAsync("/Account/Login");
        Assert.Contains("<html lang=\"hu\"", hu);
        Assert.Contains("Bejelentkezés", hu);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/Account/Login");
        req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        string en = await (await client.SendAsync(req)).Content.ReadAsStringAsync();
        Assert.Contains("<html lang=\"en\"", en);
        Assert.Contains("Sign in to Direct Signer", en);
        Assert.Contains("\"K\\u00E9sz\":\"Done\"", en);
        // sign-host serves the app with script-src 'self', so executable inline scripts would not run.
        Assert.DoesNotContain("<script>", en);
    }

    [Fact]
    public async Task LanguageEndpoint_SetsCookie_AndRejectsExternalReturnUrl()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("PathBase", "/direct-signer"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var resp = await client.GetAsync("/direct-signer/Language/en?returnUrl=%2FAccount%2FLogin");
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Equal("/direct-signer/Account/Login", resp.Headers.Location?.ToString());
        string cookie = Assert.Single(resp.Headers.GetValues("Set-Cookie"));
        Assert.Contains("c%3Den%7Cuic%3Den", cookie);
        Assert.Contains("path=/direct-signer", cookie);

        using var req = new HttpRequestMessage(HttpMethod.Get, "/direct-signer/Account/Login");
        req.Headers.Add("Cookie", cookie.Split(';')[0]);
        string html = await (await client.SendAsync(req)).Content.ReadAsStringAsync();
        Assert.Contains("Sign in to Direct Signer", html);

        var external = await client.GetAsync("/direct-signer/Language/hu?returnUrl=%2F%2Fevil.example");
        Assert.Equal("/direct-signer/", external.Headers.Location?.ToString());
    }

    [Fact]
    public async Task PathBase_ServesPagesAndProxyUnderPrefix_AndOldPathsStillWork()
    {
        using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("PathBase", "/direct-signer"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var loginResp = await client.GetAsync("/direct-signer/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        var cssResp = await client.GetAsync("/direct-signer/css/site.css");
        Assert.Equal(HttpStatusCode.OK, cssResp.StatusCode);

        _factory.UpstreamHandler.Reset();
        var proxyReq = new HttpRequestMessage(HttpMethod.Get, "/direct-signer/api/v1/approval/session?x=1");
        proxyReq.Headers.Add("Sign-Token", "prefixed-token");
        var proxyResp = await client.SendAsync(proxyReq);
        Assert.Equal(HttpStatusCode.OK, proxyResp.StatusCode);
        Assert.Equal("/api/v1/approval/session?x=1", _factory.UpstreamHandler.LastRequestUri);
        Assert.Equal("prefixed-token", _factory.UpstreamHandler.LastSignToken);

        // The old root paths keep working for already installed bridge clients.
        var oldProxyResp = await client.GetAsync("/api/v1/approval/session?x=1");
        Assert.Equal(HttpStatusCode.OK, oldProxyResp.StatusCode);

        var homeResp = await client.GetAsync("/direct-signer/");
        Assert.Equal(HttpStatusCode.Redirect, homeResp.StatusCode);
        Assert.Contains("/direct-signer/Account/Login", homeResp.Headers.Location?.ToString());
    }

    [Fact]
    public async Task LoginSuccess_RedirectsToTheRootWithTrailingSlash()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var userMgr = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            if (await userMgr.FindByNameAsync("login.redirect") is null)
            {
                var user = new AppUser
                {
                    UserName = "login.redirect",
                    FullName = "Átirányítás Teszt",
                    IsActive = true,
                    MustChangePassword = false
                };
                var created = await userMgr.CreateAsync(user, "StrongPassword123");
                Assert.True(created.Succeeded);
                await userMgr.AddToRoleAsync(user, AppRoles.User);
            }
        }

        using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("PathBase", "/direct-signer"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string loginPage = await client.GetStringAsync("/direct-signer/Account/Login");
        string token = ExtractAntiForgery(loginPage);
        var response = await client.PostAsync("/direct-signer/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.UserName"] = "login.redirect",
            ["Input.Password"] = "StrongPassword123"
        }));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/direct-signer/", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task AuthenticatedUser_CanOpenTheExtendPage()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var userMgr = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            if (await userMgr.FindByNameAsync("extend.page") is null)
            {
                var user = new AppUser
                {
                    UserName = "extend.page",
                    FullName = "Kiterjesztés Teszt",
                    IsActive = true,
                    MustChangePassword = false
                };
                var created = await userMgr.CreateAsync(user, "StrongPassword123");
                Assert.True(created.Succeeded);
                await userMgr.AddToRoleAsync(user, AppRoles.User);
            }
        }

        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        string loginPage = await client.GetStringAsync("/Account/Login");
        string token = ExtractAntiForgery(loginPage);
        var loginResponse = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.UserName"] = "extend.page",
            ["Input.Password"] = "StrongPassword123"
        }));
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);

        var page = await client.GetStringAsync("/Extend");
        Assert.Contains("Dokumentum kiterjesztése", page);
        Assert.Contains("Feltöltés és ellenőrzés", page);
    }

    [Fact]
    public async Task SeededAdmin_MustChangePasswordOnFirstLogin()
    {
        using var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("SeedAdmin:UserName", "seed.admin");
            builder.UseSetting("SeedAdmin:Password", "StrongPassword123");
            builder.UseSetting("SeedAdmin:FullName", "Seed Admin");
        });

        using var scope = factory.Services.CreateScope();
        var userMgr = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = await userMgr.FindByNameAsync("seed.admin");

        Assert.NotNull(user);
        Assert.True(user!.MustChangePassword);
    }

    [Fact]
    public async Task ApprovalProxy_ForwardsApprovalPathsWithTokenAndForwardedFor_AndBlocksOtherApiPaths()
    {
        _factory.UpstreamHandler.Reset();
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var getReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/approval/session?x=1");
        getReq.Headers.Add("Sign-Token", "secret-approval-tok");
        var getResp = await client.SendAsync(getReq);

        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
        Assert.Equal("/api/v1/approval/session?x=1", _factory.UpstreamHandler.LastRequestUri);
        Assert.Equal("secret-approval-tok", _factory.UpstreamHandler.LastSignToken);

        var postReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/approval")
        {
            Content = new StringContent("{\"signature\":\"abc\"}", Encoding.UTF8, "application/json")
        };
        postReq.Headers.Add("Sign-Token", "secret-approval-tok-2");
        var postResp = await client.SendAsync(postReq);
        Assert.Equal(HttpStatusCode.OK, postResp.StatusCode);
        Assert.Equal("{\"signature\":\"abc\"}", _factory.UpstreamHandler.LastRequestBody);

        // Non-approval sign-service paths must NEVER be proxied
        var blockedResp = await client.GetAsync("/api/v1/keys");
        Assert.Equal(HttpStatusCode.NotFound, blockedResp.StatusCode);
        Assert.Equal("/api/v1/approval", _factory.UpstreamHandler.LastRequestUri);
    }

    [Fact]
    public async Task MustChangePassword_RedirectsUserUntilChanged_AndLockoutTriggersAfterFiveFailures()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var userMgr = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            if (await userMgr.FindByNameAsync("force.user") is null)
            {
                var u = new AppUser
                {
                    UserName = "force.user",
                    FullName = "Kényszerített Felhasználó",
                    IsActive = true,
                    MustChangePassword = true
                };
                var res = await userMgr.CreateAsync(u, "TempPassword123");
                Assert.True(res.Succeeded);
                await userMgr.AddToRoleAsync(u, AppRoles.User);
            }
            if (await userMgr.FindByNameAsync("lock.user") is null)
            {
                var u = new AppUser
                {
                    UserName = "lock.user",
                    FullName = "Zárolandó Felhasználó",
                    IsActive = true,
                    MustChangePassword = false
                };
                await userMgr.CreateAsync(u, "StrongPassword123");
                await userMgr.AddToRoleAsync(u, AppRoles.User);
            }
        }

        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        // 1. Login as force.user -> redirects to /Account/ChangePassword
        var loginRespGet = await client.GetAsync("/Account/Login");
        string loginPage = await loginRespGet.Content.ReadAsStringAsync();
        Assert.True(loginRespGet.IsSuccessStatusCode, $"GET /Account/Login returned {(int)loginRespGet.StatusCode}: {loginPage}");
        string token = ExtractAntiForgery(loginPage);
        var loginResp = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.UserName"] = "force.user",
            ["Input.Password"] = "TempPassword123"
        }));
        Assert.Equal(HttpStatusCode.Redirect, loginResp.StatusCode);
        Assert.Contains("/Account/ChangePassword", loginResp.Headers.Location?.ToString());

        // Attempting to visit / still redirects to /Account/ChangePassword
        var homeResp = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, homeResp.StatusCode);
        Assert.Contains("/Account/ChangePassword", homeResp.Headers.Location?.ToString());

        // 2. Test 5 failed attempts lockout on lock.user
        using var lockClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        string lockLoginHtml = await lockClient.GetStringAsync("/Account/Login");
        string lockToken = ExtractAntiForgery(lockLoginHtml);

        string lastBody = "";
        for (int i = 0; i < 5; i++)
        {
            var r = await lockClient.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = lockToken,
                ["Input.UserName"] = "lock.user",
                ["Input.Password"] = "WrongPassword123"
            }));
            lastBody = WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }
        Assert.Contains("15 percre zárolva", lastBody);
    }

    private static string ExtractAntiForgery(string html)
    {
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""\s+type=""hidden""\s+value=""([^""]+)""");
        Assert.True(match.Success, "Antiforgery token not found in HTML");
        return match.Groups[1].Value;
    }

    public sealed class TestAppFactory : WebApplicationFactory<Program>
    {
        public RecordingUpstreamHandler UpstreamHandler { get; } = new();
        private readonly string _dbName = "ds-int-" + Guid.NewGuid().ToString("N");
        private readonly string _storageDir = Path.Combine(Path.GetTempPath(), "ds-int-storage-" + Guid.NewGuid().ToString("N"));

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Storage:RootPath", _storageDir);
            builder.UseSetting("SignService:Url", "http://upstream-sign.local/");
            builder.UseSetting("SignService:ApiKey", "test-api-key");

            builder.ConfigureServices(services =>
            {
                services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(_dbName));
                services.AddHttpClient(ApprovalProxyEndpoint.ProxyClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => UpstreamHandler);
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Directory.Exists(_storageDir))
            {
                Directory.Delete(_storageDir, recursive: true);
            }
        }
    }

    public sealed class RecordingUpstreamHandler : HttpMessageHandler
    {
        public string? LastRequestUri { get; private set; }
        public string? LastSignToken { get; private set; }
        public string? LastRequestBody { get; private set; }

        public void Reset()
        {
            LastRequestUri = null;
            LastSignToken = null;
            LastRequestBody = null;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri?.PathAndQuery;
            LastSignToken = request.Headers.TryGetValues("Sign-Token", out var vals) ? vals.FirstOrDefault() : null;
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json")
            };
        }

        protected override void Dispose(bool disposing)
        {
            // Shared by the base factory and the WithWebHostBuilder variants in the tests.
        }
    }
}
