using GlassDesk.Web.Services.Interfaces;

namespace GlassDesk.Web.Models.ViewModels;

public class PublicLookupViewModel
{
    public string? QueryPublicId { get; set; }
    public bool HasSearched { get; set; }
    public string? ErrorMessage { get; set; }
    public PublicComplaintLookupDto? Result { get; set; }
}