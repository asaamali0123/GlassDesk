using GlassDesk.Web.Data;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Dsa;
using GlassDesk.Web.Services.Implementations;
using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

// 1. Add MVC Controllers and Views
builder.Services.AddControllersWithViews();
builder.Services.AddMemoryCache();

// Allow valid 5 x 10 MB evidence batches plus multipart boundary/form overhead (55 MB)
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes;
});

builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.Limits.MaxRequestBodySize = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes;
});

// 2. Configure MongoDB, Protected Evidence Storage, IDS Analytics Client, TimeProvider & Services
builder.Services.Configure<MongoDbSettings>(
    builder.Configuration.GetSection(MongoDbSettings.SectionName));
builder.Services.Configure<EvidenceStorageSettings>(
    builder.Configuration.GetSection(EvidenceStorageSettings.SectionName));
builder.Services.Configure<IdsExtractionSettings>(
    builder.Configuration.GetSection(IdsExtractionSettings.SectionName));
builder.Services.Configure<IdsAnalyticsClientSettings>(
    builder.Configuration.GetSection(IdsAnalyticsClientSettings.SectionName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<GlassDeskDbContext>();
builder.Services.AddSingleton<IPasswordService, PasswordService>();
builder.Services.AddSingleton<IProtectedEvidenceStorage,
                              GlassDesk.Web.Services.Implementations.LocalProtectedEvidenceStorage>();

// DSA Component Registrations
builder.Services.AddSingleton<IPublicComplaintDictionaryCache, PublicComplaintDictionaryCache>();
builder.Services.AddScoped<IComplaintSimilarityEngine, ComplaintSimilarityEngine>();

builder.Services.AddScoped<DatabaseSeeder>();
builder.Services.AddScoped<ISystemAuditService,
                           GlassDesk.Web.Services.Implementations.SystemAuditService>();
builder.Services.AddScoped<INotificationService,
                           GlassDesk.Web.Services.Implementations.NotificationService>();
builder.Services.AddScoped<IEvidenceService,
                           GlassDesk.Web.Services.Implementations.EvidenceService>();
builder.Services.AddScoped<IChatService,
                           GlassDesk.Web.Services.Implementations.ChatService>();
builder.Services.AddScoped<ISlaService,
                           GlassDesk.Web.Services.Implementations.SlaService>();
builder.Services.AddScoped<IAdminStaffService,
                           GlassDesk.Web.Services.Implementations.AdminStaffService>();
builder.Services.AddScoped<IPublicLookupService,
                           GlassDesk.Web.Services.Implementations.PublicLookupService>();
builder.Services.AddScoped<IReportService,
                           GlassDesk.Web.Services.Implementations.ReportService>();
builder.Services.AddScoped<IComplaintWorkflowService,
                           GlassDesk.Web.Services.Implementations.ComplaintWorkflowService>();
builder.Services.AddScoped<IAnalyticsExtractionService,
                           GlassDesk.Web.Services.Implementations.AnalyticsExtractionService>();

// Phase 3 Module 4 & Module 5 Analytics & Predictive Client Orchestration
builder.Services.AddHttpClient<IIdsAnalyticsClient, IdsAnalyticsClient>();
builder.Services.AddHttpClient<IIdsPredictionClient, IdsPredictionClient>();
builder.Services.AddScoped<IAnalyticsOrchestrationService, AnalyticsOrchestrationService>();
builder.Services.AddScoped<IPredictiveAnalyticsService, PredictiveAnalyticsService>();

builder.Services.AddHostedService<GlassDesk.Web.Services.Implementations.ReviewDeadlineBackgroundService>();

// 3. Configure Cookie-based Authentication with immediate deactivated/modified account invalidation
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "GlassDesk.SessionAuth";
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var staffService = context.HttpContext.RequestServices.GetRequiredService<IAdminStaffService>();
                var isValid = await staffService.IsPrincipalStillValidAsync(context.Principal);
                if (!isValid)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                }
            }
        };
    });

builder.Services.AddAuthorization();

var app = builder.Build();

// 4. Run Database Seeding & Verify Protected Evidence Storage Root
using (var scope = app.Services.CreateScope())
{
    var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    try
    {
        await seeder.SeedAsync();
        _ = scope.ServiceProvider.GetRequiredService<IProtectedEvidenceStorage>();
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "An error occurred while seeding the database or initializing protected storage.");
    }
}

// 5. Configure the HTTP Request Pipeline
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();