using GlassDesk.Web.Data;
using GlassDesk.Web.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);

// 1. Add MVC Controllers and Views
builder.Services.AddControllersWithViews();
builder.Services.AddMemoryCache();

// Phase 2.5: Allow valid 5 x 10 MB evidence batches plus multipart boundary/form overhead (55 MB)
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes;
});

builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.Limits.MaxRequestBodySize = EvidenceStorageSettings.DefaultMaxMultipartRequestBodyBytes;
});

// 2. Configure MongoDB, Protected Evidence Storage, TimeProvider & Services
builder.Services.Configure<MongoDbSettings>(
    builder.Configuration.GetSection(MongoDbSettings.SectionName));
builder.Services.Configure<EvidenceStorageSettings>(
    builder.Configuration.GetSection(EvidenceStorageSettings.SectionName));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<GlassDeskDbContext>();
builder.Services.AddSingleton<IPasswordService, PasswordService>();
builder.Services.AddSingleton<GlassDesk.Web.Services.Interfaces.IProtectedEvidenceStorage,
                              GlassDesk.Web.Services.Implementations.LocalProtectedEvidenceStorage>();
builder.Services.AddScoped<DatabaseSeeder>();
builder.Services.AddScoped<GlassDesk.Web.Services.Interfaces.INotificationService,
                           GlassDesk.Web.Services.Implementations.NotificationService>();
builder.Services.AddScoped<GlassDesk.Web.Services.Interfaces.IEvidenceService,
                           GlassDesk.Web.Services.Implementations.EvidenceService>();
builder.Services.AddScoped<GlassDesk.Web.Services.Interfaces.IComplaintWorkflowService,
                           GlassDesk.Web.Services.Implementations.ComplaintWorkflowService>();
builder.Services.AddHostedService<GlassDesk.Web.Services.Implementations.ReviewDeadlineBackgroundService>();

// 3. Configure Cookie-based Authentication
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
        _ = scope.ServiceProvider.GetRequiredService<GlassDesk.Web.Services.Interfaces.IProtectedEvidenceStorage>();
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
