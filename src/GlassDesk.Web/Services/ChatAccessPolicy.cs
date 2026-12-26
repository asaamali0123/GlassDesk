using GlassDesk.Web.Domain.Entities;
using GlassDesk.Web.Domain.Enums;

namespace GlassDesk.Web.Services;

/// <summary>
/// Single authorization policy for case chat. Every chat endpoint, search filter, poll,
/// upload and attachment download is checked against these rules.
/// </summary>
public static class ChatAccessPolicy
{
    public static readonly ComplaintStatus[] VerificationStatuses =
    {
        ComplaintStatus.Submitted,
        ComplaintStatus.UnderVerification,
        ComplaintStatus.AwaitingCitizenInformation
    };

    public static bool IsSupportedRole(UserRole role) =>
        role is UserRole.Citizen or UserRole.VerificationOfficer or UserRole.DepartmentOfficer;

    public static bool IsStaff(UserRole role) =>
        role is UserRole.VerificationOfficer or UserRole.DepartmentOfficer;

    public static bool CanAccess(
        Complaint complaint,
        UserRole role,
        string? userId,
        string? departmentId,
        out string? denialReason)
    {
        denialReason = null;

        if (complaint == null || string.IsNullOrWhiteSpace(userId))
        {
            denialReason = "Unauthorized: User identity could not be verified.";
            return false;
        }

        switch (role)
        {
            case UserRole.Citizen:
                if (!string.Equals(complaint.CitizenId, userId, StringComparison.Ordinal))
                {
                    denialReason = "Unauthorized: Citizens may only open case chat for their own complaints.";
                    return false;
                }
                return true;

            case UserRole.DepartmentOfficer:
                if (string.IsNullOrWhiteSpace(departmentId))
                {
                    denialReason = "Unauthorized: Officer account is not assigned to any department.";
                    return false;
                }
                if (!string.Equals(complaint.AssignedDepartmentId, departmentId, StringComparison.Ordinal))
                {
                    denialReason = "Unauthorized: This complaint is assigned to another department.";
                    return false;
                }
                return true;

            case UserRole.VerificationOfficer:
                if (!VerificationStatuses.Contains(complaint.Status))
                {
                    denialReason = "Unauthorized: Verification Officers can only chat while a complaint is active in verification triage.";
                    return false;
                }
                return true;

            default:
                denialReason = "Unauthorized: Your role cannot access case chat.";
                return false;
        }
    }
}
