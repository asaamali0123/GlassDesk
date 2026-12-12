using System.ComponentModel.DataAnnotations;

namespace GlassDesk.Web.Models.ViewModels;

public class LoginViewModel
{
    [Required(ErrorMessage = "Email address is required")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address")]
    [Display(Name = "Email Address")]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Password is required")]
    [DataType(DataType.Password)]
    [Display(Name = "Password")]
    public string Password { get; set; } = string.Empty;

    public string? ReturnUrl { get; set; }

    /// <summary>
    /// Indicates whether the user is attempting login via the "citizen" or "staff" portal tab.
    /// </summary>
    public string AccountType { get; set; } = "citizen";
}