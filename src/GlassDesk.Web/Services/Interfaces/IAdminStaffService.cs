using System.Security.Claims;
using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services.Interfaces;

public record CreateStaffInput(
    string FullName,
    string Email,
    string Password,
    UserRole Role,
    string? DepartmentId
);

public record UpdateStaffInput(
    string UserId,
    string FullName,
    UserRole Role,
    string? DepartmentId
);

public interface IAdminStaffService
{
    Task<List<User>> GetStaffAccountsAsync();
    Task<User?> GetStaffByIdAsync(string userId);
    Task<WorkflowResult<User>> CreateStaffAsync(CreateStaffInput input, ClaimsPrincipal adminUser);
    Task<WorkflowResult<User>> UpdateStaffRoleAndDepartmentAsync(UpdateStaffInput input, ClaimsPrincipal adminUser);
    Task<WorkflowResult<User>> SetStaffActiveStatusAsync(string targetUserId, bool isActive, ClaimsPrincipal adminUser);

    /// <summary>
    /// Validates an active cookie principal against MongoDB so deactivated accounts
    /// or changed roles/departments are immediately invalidated.
    /// </summary>
    Task<bool> IsPrincipalStillValidAsync(ClaimsPrincipal? principal);
}