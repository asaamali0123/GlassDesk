using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

public class AccountController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IPasswordService _passwordService;
    private readonly IMemoryCache _memoryCache;
    private readonly ILogger<AccountController> _logger;

    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);

    public AccountController(
        GlassDeskDbContext context,
        IPasswordService passwordService,
        IMemoryCache memoryCache,
        ILogger<AccountController> logger)
    {
        _context = context;
        _passwordService = passwordService;
        _memoryCache = memoryCache;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null, string? type = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToLocal(returnUrl);
        }

        ViewData["ReturnUrl"] = returnUrl;
        var initialType = string.Equals(type?.Trim(), "staff", StringComparison.OrdinalIgnoreCase)
            ? "staff"
            : "citizen";

        return View(new LoginViewModel
        {
            ReturnUrl = returnUrl,
            AccountType = initialType
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var normalizedEmail = model.Email.Trim().ToUpperInvariant();
        var clientIp = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown_client";
        var lockoutKey = $"login_lockout_{clientIp}_{normalizedEmail}";
        var failureCountKey = $"login_failures_{clientIp}_{normalizedEmail}";

        // 1. Check for Active Temporary Lockout
        if (_memoryCache.TryGetValue(lockoutKey, out DateTime lockoutExpiryUtc))
        {
            var remainingMinutes = Math.Max(1, (int)Math.Ceiling((lockoutExpiryUtc - DateTime.UtcNow).TotalMinutes));
            _logger.LogWarning("Throttled login attempt for {Email} from {IP}. Locked for {Minutes} more minute(s).",
                normalizedEmail, clientIp, remainingMinutes);

            ModelState.AddModelError(string.Empty,
                $"Too many failed login attempts. Access is temporarily locked. Please try again in {remainingMinutes} minute(s).");
            return View(model);
        }

        // 2. Query Active User
        var user = await _context.Users
            .Find(u => u.NormalizedEmail == normalizedEmail && u.IsActive)
            .FirstOrDefaultAsync();

        // 3. Validate Credentials
        if (user == null || !_passwordService.VerifyPassword(user, model.Password, user.PasswordHash))
        {
            var currentFailures = (_memoryCache.Get<int?>(failureCountKey) ?? 0) + 1;

            if (currentFailures >= MaxFailedAttempts)
            {
                var lockoutExpiry = DateTime.UtcNow.Add(LockoutDuration);
                _memoryCache.Set(lockoutKey, lockoutExpiry, LockoutDuration);
                _memoryCache.Remove(failureCountKey);

                _logger.LogWarning("Account {Email} temporarily locked out from {IP} due to {Count} consecutive failures.",
                    normalizedEmail, clientIp, currentFailures);

                ModelState.AddModelError(string.Empty,
                    "Too many failed login attempts. For security, your account access from this location is locked for 15 minutes.");
            }
            else
            {
                _memoryCache.Set(failureCountKey, currentFailures, FailureWindow);
                var attemptsRemaining = MaxFailedAttempts - currentFailures;

                _logger.LogInformation("Failed login attempt {Count}/{Max} for {Email} from {IP}",
                    currentFailures, MaxFailedAttempts, normalizedEmail, clientIp);

                ModelState.AddModelError(string.Empty,
                    $"Invalid email address or password. ({attemptsRemaining} attempt(s) remaining before temporary lockout)");
            }

            return View(model);
        }

        // 4. Role-Based Account Type Boundary Enforcement
        var isCitizenAttempt = string.Equals(model.AccountType?.Trim(), "citizen", StringComparison.OrdinalIgnoreCase);

        if (isCitizenAttempt && user.Role != UserRole.Citizen)
        {
            _logger.LogWarning("Staff user {Email} ({Role}) attempted login via Citizen tab.", user.Email, user.Role);
            ModelState.AddModelError(string.Empty,
                "This account is registered as Staff/Official. Please switch to the 'Staff & Officials' tab to sign in.");
            return View(model);
        }

        if (!isCitizenAttempt && user.Role == UserRole.Citizen)
        {
            _logger.LogWarning("Citizen user {Email} ({Role}) attempted login via Staff tab.", user.Email, user.Role);
            ModelState.AddModelError(string.Empty,
                "This account is registered as a Citizen. Please switch to the 'Citizen' tab to sign in.");
            return View(model);
        }

        // 5. Successful Authentication: Clear failed counters immediately
        _memoryCache.Remove(failureCountKey);
        _memoryCache.Remove(lockoutKey);

        // 6. Issue Authentication Claims
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id),
            new(ClaimTypes.Name, user.FullName),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role.ToString()),
            new("DepartmentId", user.DepartmentId ?? string.Empty),
            new("DepartmentName", user.DepartmentName ?? string.Empty)
        };

        var claimsIdentity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var authProperties = new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = DateTimeOffset.UtcNow.AddHours(8)
        };

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(claimsIdentity),
            authProperties);

        _logger.LogInformation("User {Email} logged in successfully with role {Role}.", user.Email, user.Role);
        TempData["SuccessMessage"] = $"Welcome back, {user.FullName}!";

        if (string.IsNullOrEmpty(model.ReturnUrl) || !Url.IsLocalUrl(model.ReturnUrl))
        {
            return user.Role switch
            {
                UserRole.VerificationOfficer => RedirectToAction("Queue", "Verification"),
                UserRole.DepartmentOfficer => RedirectToAction("Queue", "Department"),
                UserRole.Supervisor => RedirectToAction("Reviews", "Supervisor"),
                UserRole.Administrator => RedirectToAction("Staff", "Admin"),
                UserRole.Citizen => RedirectToAction("MyComplaints", "Citizen"),
                _ => RedirectToAction("Index", "Home")
            };
        }

        return Redirect(model.ReturnUrl);
    }

    [HttpGet]
    public IActionResult Register()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToAction("Index", "Home");
        }

        return View(new RegisterViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Register(RegisterViewModel model)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var normalizedEmail = model.Email.Trim().ToUpperInvariant();

        var existingUser = await _context.Users
            .Find(u => u.NormalizedEmail == normalizedEmail)
            .FirstOrDefaultAsync();

        if (existingUser != null)
        {
            ModelState.AddModelError("Email", "An account with this email address already exists.");
            return View(model);
        }

        var newUser = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Email = model.Email.Trim(),
            NormalizedEmail = normalizedEmail,
            FullName = model.FullName.Trim(),
            Role = UserRole.Citizen,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        newUser.PasswordHash = _passwordService.HashPassword(newUser, model.Password);

        await _context.Users.InsertOneAsync(newUser);
        _logger.LogInformation("New citizen registered: {Email}", newUser.Email);

        TempData["SuccessMessage"] = "Your citizen account has been created successfully. Please sign in.";
        return RedirectToAction(nameof(Login));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        TempData["SuccessMessage"] = "You have been signed out successfully.";
        return RedirectToAction("Index", "Home");
    }

    [HttpGet]
    public IActionResult AccessDenied()
    {
        return View();
    }

    private IActionResult RedirectToLocal(string? returnUrl)
    {
        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }
        return RedirectToAction("Index", "Home");
    }
}