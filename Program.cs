using LiteDB;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PunchServerMVC.Data;
using PunchServerMVC.Models;
using PunchServerMVC.Services;
using System;
using System.Globalization;
using System.IO;
using System.Linq;

var appStartedAt = DateTime.Now;
var serverUptimeAtAppStart = TimeSpan.FromMilliseconds(Environment.TickCount64);
var appRuntimeInfo = new AppRuntimeInfo
{
    AppStartedAt = appStartedAt,
    ServerStartedAt = appStartedAt - serverUptimeAtAppStart,
    ServerUptimeAtAppStart = serverUptimeAtAppStart
};

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AuthorizeFilter());
});
builder.Services.AddSingleton(appRuntimeInfo);
builder.Services.AddSingleton<PunchRepository>();
builder.Services.AddSingleton<IRepository, PunchRepository>();
builder.Services.AddDbContext<AuthDbContext>(options =>
{
    var authDbFolder = Path.Combine(AppContext.BaseDirectory, "Punchdata");
    Directory.CreateDirectory(authDbFolder);
    options.UseSqlite($"Data Source={Path.Combine(authDbFolder, "Auth.db")}");
});
builder.Services
    .AddIdentity<ApplicationUser, ApplicationRole>(options =>
    {
        options.Password.RequiredLength = 1;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredUniqueChars = 1;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.User.RequireUniqueEmail = false;
    })
    .AddEntityFrameworkStores<AuthDbContext>()
    .AddDefaultTokenProviders();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/Login";
    options.ExpireTimeSpan = TimeSpan.FromDays(30);
    options.SlidingExpiration = true;
});
builder.Services.Configure<Microsoft.AspNetCore.Identity.SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromMinutes(5);
});
builder.Services.AddScoped<EmployeeUserSyncService>();
builder.Services.AddScoped<UserAccessService>();
builder.Services.AddScoped<ClientNetworkInfoService>();
builder.Services.AddScoped<AuditLogService>();
builder.Services.AddScoped<UserSessionService>();
builder.Services.AddScoped<EmployeePersonalIdVerificationService>();
builder.Services.AddHttpClient<TaxPayerPublicInfoService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddHttpClient<WaybillNameLookupService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddSingleton<OneCExchangeCoordinator>();
builder.Services.AddSingleton<OneCExchangeState>();
builder.Services.AddHttpClient(OneCExchangeWorker.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromMinutes(5);
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddHostedService<AutoPunchOutWorker>();
builder.Services.AddHostedService<DatabaseBackupWorker>();
builder.Services.AddHostedService<ProfilePictureAssignmentWorker>();
builder.Services.AddHostedService<KioskOfflineNotificationWorker>();
builder.Services.AddHostedService<TelegramCommandWorker>();
builder.Services.AddHostedService<SystemAlertWorker>();
builder.Services.AddHostedService<SmartNotificationWorker>();
builder.Services.AddHostedService<EmployeePersonalIdVerificationStartupWorker>();
builder.Services.AddHostedService<OneCExchangeWorker>();
builder.Host.UseWindowsService();
// builder.Services.AddSingleton<IOrganisationRepository, OrganisationRepository>();

builder.WebHost.ConfigureKestrel(options =>
{
    var httpPort = builder.Configuration.GetValue<int?>("Server:HttpPort") ?? 5067;
    options.ListenAnyIP(httpPort);

    var httpsEnabled = builder.Configuration.GetValue<bool>("Server:Https:Enabled");
    if (!httpsEnabled)
        return;

    var httpsPort = builder.Configuration.GetValue<int?>("Server:Https:Port") ?? 5068;
    var certificatePath = builder.Configuration["Server:Https:CertificatePath"];
    var certificatePassword = builder.Configuration["Server:Https:CertificatePassword"];

    if (string.IsNullOrWhiteSpace(certificatePath) || !File.Exists(certificatePath))
        throw new InvalidOperationException($"HTTPS is enabled, but certificate file was not found: {certificatePath}");

    options.ListenAnyIP(httpsPort, listenOptions =>
    {
        listenOptions.UseHttps(certificatePath, certificatePassword);
    });
});

var dataFolder = Path.Combine(AppContext.BaseDirectory, "Punchdata");
var upgradeBackup = DeploymentSafety.Prepare(dataFolder, AppRelease.Version);
var app = builder.Build();
await AuthDataSeeder.SeedAsync(app.Services);

if (args.Any(arg => string.Equals(arg, "--seed-demo-data", StringComparison.OrdinalIgnoreCase)))
{
    DemoDataSeeder.Seed(app.Services.GetRequiredService<IRepository>(), DateTime.Today);
    return;
}

app.Services.GetRequiredService<IRepository>().AddAppStartupLog(new AppStartupLog
{
    AppVersion = AppRelease.Version,
    UpgradeBackup = upgradeBackup,
    BuiltUtc = AppRelease.BuiltUtc,
    StartedAt = appRuntimeInfo.AppStartedAt,
    ServerStartedAt = appRuntimeInfo.ServerStartedAt,
    MachineName = Environment.MachineName,
    EnvironmentName = app.Environment.EnvironmentName,
    BaseDirectory = AppContext.BaseDirectory
});

app.Lifetime.ApplicationStarted.Register(() => DeploymentSafety.MarkStarted(dataFolder, AppRelease.Version));

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
}

app.UseStaticFiles();

app.UseRouting();

app.Use(async (context, next) =>
{
    var requestedLanguage = context.Request.Cookies["PunchServer.Language"];
    var uiCultureName = requestedLanguage is "ka-GE" or "en" ? requestedLanguage : "en";

    // Text-only localization: change UI resource lookup without changing date/number formats.
    CultureInfo.CurrentUICulture = new CultureInfo(uiCultureName);

    await next();
});

app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var userSessionService = context.RequestServices.GetRequiredService<UserSessionService>();
        var sessionIsValid = await userSessionService.ValidateAndTouchCurrentSessionAsync(context.User);
        if (!sessionIsValid)
        {
            var signInManager = context.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>();
            await signInManager.SignOutAsync();
            context.Response.Cookies.Delete(UserSessionService.SessionCookieName);
            context.Response.Redirect("/Account/Login");
            return;
        }
    }

    await next();
});
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true)
    {
        var path = context.Request.Path;
        var canContinue =
            path.StartsWithSegments("/Account/ChangePassword") ||
            path.StartsWithSegments("/Account/Logout");

        if (!canContinue)
        {
            var userManager = context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
            var user = await userManager.GetUserAsync(context.User);
            if (user?.MustChangePassword == true)
            {
                var returnUrl = context.Request.PathBase + context.Request.Path + context.Request.QueryString;
                context.Response.Redirect($"/Account/ChangePassword?returnUrl={Uri.EscapeDataString(returnUrl)}");
                return;
            }
        }
    }

    await next();
});
app.UseAuthorization();

app.MapControllerRoute(
    name: "root",
    pattern: "",
    defaults: new { controller = "Home", action = "Dashboard" });

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
