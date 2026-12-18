using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Models;

namespace PUPaperTracker.ViewComponents;

public class NotificationBellViewComponent : ViewComponent
{
    private readonly AppDbContext _db;

    public NotificationBellViewComponent(AppDbContext db) => _db = db;

    public async Task<IViewComponentResult> InvokeAsync()
    {
        if (User.Identity?.IsAuthenticated != true || !User.IsInRole(nameof(UserRole.Student)))
            return Content("");

        var principal = User as ClaimsPrincipal ?? HttpContext.User;
        var studentId = principal.GetUserId();
        var unread = await _db.ProposalNotifications.AsNoTracking()
            .CountAsync(n => n.RecipientUserId == studentId && !n.IsRead);
        return View(new NotificationBellViewModel { UnreadCount = unread });
    }
}
