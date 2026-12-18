using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;

namespace PUPaperTracker.Controllers;

// V2 student dashboard (Figma "05 Student Home"). Only logged-in students can open it.
[Authorize(Roles = "Student")]
public class DashboardController : Controller
{
    private readonly AppDbContext _db;

    public DashboardController(AppDbContext db) => _db = db;

    public async Task<IActionResult> Index()
    {
        // The student's own record (name and ID number came from the student records during Sign Up)
        var me = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == User.GetUserId());
        return View(me);
    }
}
