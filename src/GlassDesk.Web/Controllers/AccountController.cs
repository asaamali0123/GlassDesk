using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Models.ViewModels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Controllers;

public class AccountController : Controller
{
    private readonly GlassDeskDbContext _context;
    private readonly IPasswordService _passwordService;
    private readonly ILogger<AccountController> _logger;

    public AccountController(
        GlassDeskDbContext context,
        IPasswordService passwordService,
        ILogger<AccountController> logger)
    {
        _context = context;
        _passwordService = passwordService;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToLocal(returnUrl);
        }

        ViewData["ReturnUrl"] = returnUrl;
        return View(new LoginViewModel { ReturnUrl = returnUrl });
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
        var user = await _context.Users
            .Find(u => u.NormalizedEmail == normalizedEmail && u.IsActive)
            .FirstOrDefaultAsync();

        if (user == null || !_passwordService.VerifyPassword(user, model.Password, user.PasswordHash))
        {
            ModelState.AddModelError(string.Empty, "Invalid email address or password.");
            return View(model);
        }

        // Issue Claims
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

        // Redirect based on role if no specific return URL
        if (string.IsNullOrEmpty(model.ReturnUrl) || !Url.IsLocalUrl(model.ReturnUrl))
        {
            return user.Role switch
            {
                UserRole.VerificationOfficer => RedirectToAction("Queue", "Verification"),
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

        // Check for existing account
        var existingUser = await _context.Users
            .Find(u => u.NormalizedEmail == normalizedEmail)
            .FirstOrDefaultAsync();

        if (existingUser != null)
        {
            ModelState.AddModelError("Email", "An account with this email address already exists.");
            return View(model);
        }

        // Enforce: Public signup strictly creates Citizen accounts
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