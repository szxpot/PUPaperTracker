using Microsoft.EntityFrameworkCore;
using PUPaperTracker.Models;

namespace PUPaperTracker.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<User> Users => Set<User>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<SimilarityMatch> SimilarityMatches => Set<SimilarityMatch>();
    public DbSet<ArchivePaper> ArchivePapers => Set<ArchivePaper>();
    public DbSet<AppSetting> Settings => Set<AppSetting>();
    public DbSet<EmailOtp> EmailOtps => Set<EmailOtp>();
    public DbSet<ProposalNotification> ProposalNotifications => Set<ProposalNotification>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // (Two users can never share an email or an ID number: the admin's create-user code checks this.)

        // Proposal points to User twice (the student who wrote it and the chosen adviser)
        b.Entity<Proposal>()
            .HasOne(p => p.Student).WithMany().HasForeignKey(p => p.StudentId)
            .OnDelete(DeleteBehavior.Cascade);
        // A proposal can have several co-authors (other students).
        // The link to a user does not cascade: the admin delete code removes a user's co-author links itself.
        b.Entity<Proposal>()
            .HasMany(p => p.CoAuthors).WithMany()
            .UsingEntity<Dictionary<string, object>>(
                "ProposalCoAuthors",
                toUser => toUser.HasOne<User>().WithMany().HasForeignKey("UserId").OnDelete(DeleteBehavior.NoAction),
                toProposal => toProposal.HasOne<Proposal>().WithMany().HasForeignKey("ProposalId").OnDelete(DeleteBehavior.Cascade));
        b.Entity<Proposal>()
            .HasOne(p => p.Faculty).WithMany().HasForeignKey(p => p.FacultyId)
            .OnDelete(DeleteBehavior.Restrict);

        b.Entity<ProposalNotification>()
            .HasOne<User>().WithMany().HasForeignKey(n => n.RecipientUserId)
            .OnDelete(DeleteBehavior.Cascade);
        b.Entity<ProposalNotification>()
            .HasOne<Proposal>().WithMany().HasForeignKey(n => n.ProposalId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
