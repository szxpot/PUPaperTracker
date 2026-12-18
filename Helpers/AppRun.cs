namespace PUPaperTracker.Helpers;

// A new value every time the app starts. Nothing is kept between runs, so a login made in an earlier run
// must not work now (user ids are handed out again from 1, and an old login could point to a new person).
public static class AppRun
{
    public static readonly string Id = Guid.NewGuid().ToString();
}
