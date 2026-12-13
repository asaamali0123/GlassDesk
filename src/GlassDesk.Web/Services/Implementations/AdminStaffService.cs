using System.Net.Mail;
using System.Security.Claims;
using GlassDesk.Web.Data;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;
using GlassDesk.Web.Infrastructure;
using GlassDesk.Web.Services.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace GlassDesk.Web.Services.Implementations;

public class AdminStaffService : IAdminStaffService
{
    private readonly GlassDeskDbContext _context;
    private readonly IPasswordService _passwordService;
    private readonly ISystemAuditService? _systemAuditService;
    private readonly ILogger<AdminStaffService> _logger;
    private readonly TimeProvider _timeProvider;

    private static readonly UserRole[] PermittedStaffRoles =
    {
        UserRole.VerificationOfficer,
        UserRole.DepartmentOfficer,
        UserRole.Supervisor,
        UserRole.Administrator
    };

    public AdminStaffService(
        GlassDeskDbContext context,
        IPasswordService passwordService,
        ILogger<AdminStaffService> logger,
        ISystemAuditService? systemAuditService = null,
        TimeProvider? timeProvider = null)
    {
        _context = context;
        _passwordService = passwordService;
        _logger = logger;
        _systemAuditService = systemAuditService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<List<User>> GetStaffAccountsAsync()
    {
        return await _context.Users
            .Find(u => u.Role != UserRole.Citizen)
            .SortBy(u => u.Role)
            .ThenBy(u => u.FullName)
            .ToListAsync();
    }

    public async Task<User?> GetStaffByIdAsync(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId) || !ObjectId.TryParse(userId, out _))
        {
            return null;
        }

        return await _context.Users
            .Find(u => u.Id == userId && u.Role != UserRole.Citizen)
            .FirstOrDefaultAsync();
    }

    public async Task<WorkflowResult<User>> CreateStaffAsync(CreateStaffInput input, ClaimsPrincipal adminUser)
    {
        if (!adminUser.IsInRole(UserRole.Administrator.ToString()))
        {
            return WorkflowResult<User>.Fail("Unauthorized: Only Administrators may provision staff accounts.");
        }

        var fullName = input.FullName?.Trim() ?? string.Empty;
        if (fullName.Length < 3 || fullName.Length > 100)
        {
            return WorkflowResult<User>.Fail("Validation error: Full name must be between 3 and 100 characters.");
        }

        var email = input.Email?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || !IsValidEmail(email))
        {
            return WorkflowResult<User>.Fail("Validation error: A valid email address is required.");
        }

        if (string.IsNullOrEmpty(input.Password) || input.Password.Length < 12)
        {
            return WorkflowResult<User>.Fail("Validation error: Staff password must be at least 12 characters long.");
        }

        if (!PermittedStaffRoles.Contains(input.Role))
        {
            return WorkflowResult<User>.Fail("Validation error: Only staff roles (VerificationOfficer, DepartmentOfficer, Supervisor, Administrator) may be provisioned here.");
        }

        var deptCheck = await ResolveDepartmentForRoleAsync(input.Role, input.DepartmentId);
        if (!deptCheck.Success)
        {
            return WorkflowResult<User>.Fail(deptCheck.ErrorMessage!);
        }

        var normalizedEmail = email.ToUpperInvariant();
        var existing = await _context.Users
            .Find(u => u.NormalizedEmail == normalizedEmail)
            .AnyAsync();

        if (existing)
        {
            return WorkflowResult<User>.Fail("An account with this email address already exists.");
        }

        var (deptId, deptName) = deptCheck.Value;
        var newUser = new User
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Email = email,
            NormalizedEmail = normalizedEmail,
            FullName = fullName,
            Role = input.Role,
            DepartmentId = deptId,
            DepartmentName = deptName,
            IsActive = true,
            CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime
        };
        newUser.PasswordHash = _passwordService.HashPassword(newUser, input.Password);

        try
        {
            await _context.Users.InsertOneAsync(newUser);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return WorkflowResult<User>.Fail("An account with this email address already exists.");
        }

        if (_systemAuditService != null)
        {
            await _systemAuditService.LogAsync(
                "StaffCreated",
                adminUser,
                "User",
                newUser.Id,
                newUser.Email,
                $"Created staff account '{newUser.FullName}' with role {newUser.Role}.",
                deptName != null ? $"Assigned department: {deptName}" : null);
        }

        _logger.LogInformation("Staff account {Email} created with role {Role} by Administrator.", newUser.Email, newUser.Role);
        return WorkflowResult<User>.Ok(newUser);
    }

    public async Task<WorkflowResult<User>> UpdateStaffRoleAndDepartmentAsync(UpdateStaffInput input, ClaimsPrincipal adminUser)
    {
        if (!adminUser.IsInRole(UserRole.Administrator.ToString()))
        {
            return WorkflowResult<User>.Fail("Unauthorized: Only Administrators may modify staff accounts.");
        }

        if (string.IsNullOrWhiteSpace(input.UserId) || !ObjectId.TryParse(input.UserId, out _))
        {
            return WorkflowResult<User>.Fail("Staff account was not found.");
        }

        var fullName = input.FullName?.Trim() ?? string.Empty;
        if (fullName.Length < 3 || fullName.Length > 100)
        {
            return WorkflowResult<User>.Fail("Validation error: Full name must be between 3 and 100 characters.");
        }

        if (!PermittedStaffRoles.Contains(input.Role))
        {
            return WorkflowResult<User>.Fail("Validation error: Selected role is not a valid staff role.");
        }

        var targetUser = await _context.Users
            .Find(u => u.Id == input.UserId && u.Role != UserRole.Citizen)
            .FirstOrDefaultAsync();

        if (targetUser == null)
        {
            return WorkflowResult<User>.Fail("Staff account was not found.");
        }

        var deptCheck = await ResolveDepartmentForRoleAsync(input.Role, input.DepartmentId);
        if (!deptCheck.Success)
        {
            return WorkflowResult<User>.Fail(deptCheck.ErrorMessage!);
        }

        var isDemotingActiveAdmin = targetUser.Role == UserRole.Administrator &&
                                    targetUser.IsActive &&
                                    input.Role != UserRole.Administrator;

        if (isDemotingActiveAdmin)
        {
            var otherActiveAdmins = await _context.Users.CountDocumentsAsync(
                u => u.Role == UserRole.Administrator && u.IsActive && u.Id != targetUser.Id);
            if (otherActiveAdmins == 0)
            {
                return WorkflowResult<User>.Fail(
                    "Operation blocked: Cannot demote the last active Administrator. At least one active Administrator must remain.");
            }
        }

        var prevName = targetUser.FullName;
        var prevRole = targetUser.Role;
        var prevDeptId = targetUser.DepartmentId;
        var prevDeptName = targetUser.DepartmentName;
        var (newDeptId, newDeptName) = deptCheck.Value;

        var update = Builders<User>.Update
            .Set(u => u.FullName, fullName)
            .Set(u => u.Role, input.Role)
            .Set(u => u.DepartmentId, newDeptId)
            .Set(u => u.DepartmentName, newDeptName);

        var updateResult = await _context.Users.UpdateOneAsync(
            u => u.Id == targetUser.Id && u.Role == prevRole && u.IsActive == targetUser.IsActive,
            update);

        if (updateResult.ModifiedCount == 0 &&
            (prevName != fullName || prevRole != input.Role || prevDeptId != newDeptId))
        {
            return WorkflowResult<User>.Fail("Update failed: Staff account was modified concurrently. Please reload and try again.");
        }

        // Concurrent guard: ensure at least 1 active Administrator remains after demotion
        if (isDemotingActiveAdmin)
        {
            var remainingAdmins = await _context.Users.CountDocumentsAsync(
                u => u.Role == UserRole.Administrator && u.IsActive);

            if (remainingAdmins == 0)
            {
                var rollback = Builders<User>.Update
                    .Set(u => u.FullName, prevName)
                    .Set(u => u.Role, prevRole)
                    .Set(u => u.DepartmentId, prevDeptId)
                    .Set(u => u.DepartmentName, prevDeptName);

                await _context.Users.UpdateOneAsync(u => u.Id == targetUser.Id, rollback);
                return WorkflowResult<User>.Fail(
                    "Operation blocked: Concurrent modification would leave zero active Administrators. Demotion rolled back.");
            }
        }

        targetUser.FullName = fullName;
        targetUser.Role = input.Role;
        targetUser.DepartmentId = newDeptId;
        targetUser.DepartmentName = newDeptName;

        if (_systemAuditService != null)
        {
            await _systemAuditService.LogAsync(
                "StaffUpdated",
                adminUser,
                "User",
                targetUser.Id,
                targetUser.Email,
                $"Updated staff account '{targetUser.Email}'.",
                $"Role: {prevRole} -> {input.Role}; Dept: {prevDeptName ?? "None"} -> {newDeptName ?? "None"}");
        }

        return WorkflowResult<User>.Ok(targetUser);
    }

    public async Task<WorkflowResult<User>> SetStaffActiveStatusAsync(string targetUserId, bool isActive, ClaimsPrincipal adminUser)
    {
        if (!adminUser.IsInRole(UserRole.Administrator.ToString()))
        {
            return WorkflowResult<User>.Fail("Unauthorized: Only Administrators may activate or deactivate staff accounts.");
        }

        if (string.IsNullOrWhiteSpace(targetUserId) || !ObjectId.TryParse(targetUserId, out _))
        {
            return WorkflowResult<User>.Fail("Staff account was not found.");
        }

        var targetUser = await _context.Users
            .Find(u => u.Id == targetUserId && u.Role != UserRole.Citizen)
            .FirstOrDefaultAsync();

        if (targetUser == null)
        {
            return WorkflowResult<User>.Fail("Staff account was not found.");
        }

        if (targetUser.IsActive == isActive)
        {
            return WorkflowResult<User>.Fail(isActive
                ? $"Account '{targetUser.Email}' is already active."
                : $"Account '{targetUser.Email}' is already inactive.");
        }

        var isDeactivatingAdmin = !isActive && targetUser.Role == UserRole.Administrator && targetUser.IsActive;
        if (isDeactivatingAdmin)
        {
            var otherActiveAdmins = await _context.Users.CountDocumentsAsync(
                u => u.Role == UserRole.Administrator && u.IsActive && u.Id != targetUser.Id);

            if (otherActiveAdmins == 0)
            {
                return WorkflowResult<User>.Fail(
                    "Operation blocked: Cannot deactivate the last active Administrator. At least one active Administrator must remain.");
            }
        }

        var updateResult = await _context.Users.UpdateOneAsync(
            u => u.Id == targetUser.Id && u.IsActive == !isActive && u.Role == targetUser.Role,
            Builders<User>.Update.Set(u => u.IsActive, isActive));

        if (updateResult.ModifiedCount == 0)
        {
            return WorkflowResult<User>.Fail("Account status changed concurrently. Please reload and try again.");
        }

        if (isDeactivatingAdmin)
        {
            var remainingAdmins = await _context.Users.CountDocumentsAsync(
                u => u.Role == UserRole.Administrator && u.IsActive);

            if (remainingAdmins == 0)
            {
                await _context.Users.UpdateOneAsync(
                    u => u.Id == targetUser.Id,
                    Builders<User>.Update.Set(u => u.IsActive, true));
                return WorkflowResult<User>.Fail(
                    "Operation blocked: Concurrent deactivation would leave zero active Administrators. Action rolled back.");
            }
        }

        targetUser.IsActive = isActive;

        if (_systemAuditService != null)
        {
            await _systemAuditService.LogAsync(
                isActive ? "StaffActivated" : "StaffDeactivated",
                adminUser,
                "User",
                targetUser.Id,
                targetUser.Email,
                isActive
                    ? $"Activated staff account '{targetUser.Email}' ({targetUser.Role})."
                    : $"Deactivated staff account '{targetUser.Email}' ({targetUser.Role}).");
        }

        return WorkflowResult<User>.Ok(targetUser);
    }

    public async Task<bool> IsPrincipalStillValidAsync(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return false;
        }

        var userId = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId) || !ObjectId.TryParse(userId, out _))
        {
            return false;
        }

        var roleClaim = principal.FindFirstValue(ClaimTypes.Role);
        var deptClaim = principal.FindFirstValue("DepartmentId") ?? string.Empty;

        var userRecord = await _context.Users
            .Find(u => u.Id == userId)
            .Project(u => new { u.IsActive, u.Role, u.DepartmentId })
            .FirstOrDefaultAsync();

        if (userRecord == null || !userRecord.IsActive)
        {
            return false;
        }

        if (!string.Equals(userRecord.Role.ToString(), roleClaim, StringComparison.Ordinal))
        {
            return false;
        }

        var dbDept = userRecord.DepartmentId ?? string.Empty;
        if (!string.Equals(dbDept, deptClaim, StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    private async Task<WorkflowResult<(string? DeptId, string? DeptName)>> ResolveDepartmentForRoleAsync(
        UserRole role,
        string? requestedDepartmentId)
    {
        if (role != UserRole.DepartmentOfficer)
        {
            return WorkflowResult<(string?, string?)>.Ok((null, null));
        }

        if (string.IsNullOrWhiteSpace(requestedDepartmentId) || !ObjectId.TryParse(requestedDepartmentId, out _))
        {
            return WorkflowResult<(string?, string?)>.Fail(
                "Validation error: A valid active department must be assigned for Department Officers.");
        }

        var dept = await _context.Departments
            .Find(d => d.Id == requestedDepartmentId && d.IsActive)
            .FirstOrDefaultAsync();

        if (dept == null)
        {
            return WorkflowResult<(string?, string?)>.Fail(
                "Validation error: Selected department is invalid or currently inactive.");
        }

        return WorkflowResult<(string?, string?)>.Ok((dept.Id, dept.Name));
    }

    private static bool IsValidEmail(string email)
    {
        try
        {
            var addr = new MailAddress(email);
            return string.Equals(addr.Address, email, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}