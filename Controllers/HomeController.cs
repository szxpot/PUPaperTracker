using Microsoft.AspNetCore.Mvc;

namespace PUPaperTracker.Controllers;

public class HomeController : Controller
{
    // Visitors see the landing page; logged-in users go straight to their own portal
    public IActionResult Index()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            if (User.IsInRole("Admin")) return RedirectToAction("Index", "Admin");
            if (User.IsInRole("Faculty")) return RedirectToAction("Index", "Faculty");
            return RedirectToAction("Index", "Dashboard");   // V2 student dashboard
        }
        return View();
    }
}
