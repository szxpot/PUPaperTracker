using PUPaperTracker.Helpers;
using PUPaperTracker.Models;

namespace PUPaperTracker.Data;

public static class DbSeeder
{
    // Nothing is kept between runs: uploaded proposal documents are removed, like the data
    public static void ClearUploads(string webRootPath)
    {
        var folder = Path.Combine(webRootPath, "uploads");
        if (!Directory.Exists(folder)) return;

        foreach (var pattern in new[] { "*.pdf", "*.docx" })
            foreach (var file in Directory.GetFiles(folder, pattern))
                File.Delete(file);
    }

    public static void Seed(AppDbContext db)
    {
        db.Database.EnsureCreated();   // prepares the in-memory store

        if (!db.Settings.Any())
            db.Settings.Add(new AppSetting { TitleThreshold = 45, AbstractThreshold = 45, PdfThreshold = 30 });

        // Default staff test accounts: always present, with the right role and a working password.
        // MustChangePassword is false so the reported credentials open the dashboards directly.
        EnsureStaffAccount(db, "Department Admin", "ADMIN001", "admin@pup.edu.ph", "Admin@123", UserRole.Admin);
        EnsureStaffAccount(db, "Sample Faculty Adviser", "FAC001", "faculty@pup.edu.ph", "Faculty@123", UserRole.Faculty);

        if (!db.Users.Any())
        {
            // V2: student records for Sign Up. A student signs up with one of these webmails; after the 6-digit
            // code is confirmed, the name and ID number below belong to their new account.
            // PROTOTYPE ONLY: replace these with your group's real PUP webmails, names and student numbers.
            // (ID format: 9 digits + 2 letters + 1 digit. Webmail must end with @iskolarngbayan.pup.edu.ph, in lowercase.)
            db.Users.AddRange(
                TestStudent("Lyn P. Omandam", "202502559MN0", "lynpomandam@iskolarngbayan.pup.edu.ph"),
                TestStudent("Bon Gabriel Drio", "202505243MN0", "bongabrielldrio@iskolarngbayan.pup.edu.ph"),
                TestStudent("Juan Dela Cruz", "202600001MN0", "juandelacruz@iskolarngbayan.pup.edu.ph"),
                TestStudent("Maria Santos", "202600002MN0", "mariasantos@iskolarngbayan.pup.edu.ph"),
                TestStudent("Jose Rizal", "202600003MN0", "joserizal@iskolarngbayan.pup.edu.ph"));
        }

        // Sample entries so the repository is not empty on a fresh install.
        // The admin can delete them from Admin > Archives.
        if (!db.ArchivePapers.Any())
        {
            db.ArchivePapers.AddRange(
                Sample("Web-Based Enrollment System with SMS Notification for a Public Senior High School", 2022,
                    "This study developed a web-based enrollment system that lets senior high school students register online and receive SMS notifications about their enrollment status. The system reduces long queues, lowers encoding errors, and gives the registrar a dashboard for monitoring enrollees per strand.",
                    "The researchers used the Agile development method and surveyed teachers, registrar staff and students to gather requirements. The system was tested for functionality and usability, and respondents rated it highly in speed, accuracy and ease of use compared with the manual enrollment process."),
                Sample("Mobile Application for Real-Time Jeepney Route Tracking in Metro Manila", 2023,
                    "This capstone presents a mobile application that shows commuters the live location of jeepneys and the routes they travel across Metro Manila. Drivers share their position through a lightweight tracker, and commuters can search a destination to see which routes and stops to take.",
                    "The application was built with a cross-platform framework and a cloud database for location updates. Field testing with commuters and drivers showed that the estimated arrival times were close to the actual arrival times, and most users said it helped them plan their trips better."),
                Sample("Inventory and Sales Monitoring System for Small Retail Stores Using Barcode Scanning", 2021,
                    "This project designed an inventory and sales monitoring system for small retail stores. Store owners scan product barcodes to record stock and sales, and the system produces daily reports, low stock alerts and a summary of the best selling items.",
                    "The system was developed using the waterfall model and evaluated by store owners and cashiers. The results showed that barcode scanning shortened transaction time and reduced counting mistakes during stock checks."));
        }

        db.SaveChanges();
    }

    // Adds a default staff account only when its webmail is not in the store yet,
    // so other accounts (including the V2 student records) are never overwritten.
    private static void EnsureStaffAccount(AppDbContext db, string fullName, string idNumber,
        string email, string password, UserRole role)
    {
        if (db.Users.Any(u => u.Email == email)) return;

        db.Users.Add(new User
        {
            FullName = fullName,
            IdNumber = idNumber,
            Email = email,
            PasswordHash = PasswordHelper.Hash(password),
            MustChangePassword = false,
            IsEmailVerified = true,
            Role = role
        });
    }

    // A student who exists but has not finished Sign Up yet: no password, webmail not confirmed
    private static User TestStudent(string fullName, string idNumber, string email) => new()
    {
        FullName = fullName,
        IdNumber = idNumber,
        Email = email,
        PasswordHash = "",
        MustChangePassword = false,
        IsEmailVerified = false,
        Role = UserRole.Student
    };

    private static ArchivePaper Sample(string title, int year, string abstractText, string body) => new()
    {
        Title = title,
        Authors = "Sample Author A., Sample Author B. (sample data)",
        Year = year,
        Abstract = abstractText,
        FileName = "",
        ExtractedText = abstractText + " " + body
    };
}
