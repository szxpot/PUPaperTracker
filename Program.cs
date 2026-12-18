using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Data;
using PUPaperTracker.Helpers;
using PUPaperTracker.Services;

var builder = WebApplication.CreateBuilder(args);

// MVC (controllers + Razor views)
builder.Services.AddControllersWithViews();

// Data: kept in memory only. There is no database server and no database file, so every run of the app
// starts empty (apart from the default data added below) and nothing is saved when the app stops.
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseInMemoryDatabase("PUPaperTracker"));

// Login system based on cookies
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/Denied";

        // On every request: if the account was deleted meanwhile, end the session
        options.Events.OnValidatePrincipal = async context =>
        {
            // A login from an earlier run of the app is not valid anymore (nothing is kept between runs)
            if (context.Principal?.FindFirst("run")?.Value != AppRun.Id)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }

            var idText = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();

            if (!int.TryParse(idText, out var userId)
                || !await db.Users.AnyAsync(u => u.Id == userId && !u.IsDeleted))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }
        };
    });

// Our own services
builder.Services.AddScoped<PdfTextService>();
builder.Services.AddSingleton<ArchiveCache>();
builder.Services.AddScoped<SimilarityService>();
builder.Services.AddScoped<RepositoryService>();
builder.Services.AddScoped<ArchiveService>();
builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<OtpService>();   // V2: email verification codes

var app = builder.Build();

// At every start: load the default data (admin and faculty accounts, limits, sample papers) and remove PDFs left from the last run
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    DbSeeder.Seed(db);
    DbSeeder.ClearUploads(app.Environment.WebRootPath);
}

// Uploaded documents are private: the static file middleware must never serve /uploads directly.
// Authorized access goes through DocumentController/Download instead.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/uploads", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();

// Users flagged "must change password" can only open the change-password page or log out
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (context.User.HasClaim("MustChangePassword", "true")
        && !path.StartsWithSegments("/Account/ChangePassword")
        && !path.StartsWithSegments("/Account/Logout"))
    {
        context.Response.Redirect("/Account/ChangePassword");
        return;
    }
    await next();
});

app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
