using GlassDesk.Web.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GlassDesk.Web.Controllers;

[Authorize]
public class NotificationsController : Controller
{
    private readonly INotificationService _notificationService;

    public NotificationsController(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var notifications = await _notificationService.GetUserNotificationsAsync(User, 50);
        ViewBag.UnreadCount = await _notificationService.GetUnreadCountAsync(User);
        return View(notifications);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(string id, string? returnUrl = null)
    {
        var marked = await _notificationService.MarkAsReadAsync(id, User);
        if (!marked)
        {
            TempData["ErrorMessage"] = "Notification could not be updated or was not found.";
        }

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return Redirect(returnUrl);
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead()
    {
        var count = await _notificationService.MarkAllAsReadAsync(User);
        if (count > 0)
        {
            TempData["SuccessMessage"] = $"Marked {count} notification(s) as read.";
        }
        return RedirectToAction(nameof(Index));
    }
}