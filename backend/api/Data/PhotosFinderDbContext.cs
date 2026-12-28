using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using PhotosFinder.Api.Models;

namespace PhotosFinder.Api.Data;

public sealed class PhotosFinderDbContext(DbContextOptions<PhotosFinderDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Event> Events => Set<Event>();
    public DbSet<Position> Positions => Set<Position>();
    public DbSet<Photo> Photos => Set<Photo>();
    public DbSet<PhotoFaceEmbedding> PhotoFaceEmbeddings => Set<PhotoFaceEmbedding>();
    public DbSet<PhotoStorageCleanupIssue> PhotoStorageCleanupIssues => Set<PhotoStorageCleanupIssue>();
    public DbSet<CloudinaryStorageSettings> CloudinaryStorageSettings => Set<CloudinaryStorageSettings>();
    public DbSet<PhotographerInvitation> PhotographerInvitations => Set<PhotographerInvitation>();
    public DbSet<PhotographerPositionAssignment> PhotographerPositionAssignments => Set<PhotographerPositionAssignment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Event>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(160).IsRequired();
            entity.Property(e => e.PublicToken).HasMaxLength(96).IsRequired();
            entity.Property(e => e.FaceSearchEnabled).HasDefaultValue(true);
            entity.Property(e => e.WatermarkSize).HasDefaultValue("medium");
            entity.Property(e => e.WatermarkPosition).HasDefaultValue("bottom-right");
            entity.Property(e => e.WatermarkOpacity).HasDefaultValue(80);
            entity.HasIndex(e => e.PublicToken).IsUnique();
            entity.HasMany(e => e.Positions).WithOne(p => p.Event).HasForeignKey(p => p.EventId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(e => e.Photos).WithOne(p => p.Event).HasForeignKey(p => p.EventId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Position>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Name).HasMaxLength(96).IsRequired();
            entity.Property(p => p.StoragePrefix).HasMaxLength(384).IsRequired();
            entity.HasIndex(p => new { p.EventId, p.Name }).IsUnique();
            entity.HasMany(p => p.Photos).WithOne(p => p.Position).HasForeignKey(p => p.PositionId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Photo>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.FileName).HasMaxLength(255).IsRequired();
            entity.Property(p => p.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(p => p.StorageKey).HasMaxLength(512).IsRequired();
            entity.Property(p => p.ContentType).HasMaxLength(64).IsRequired();
            entity.HasIndex(p => new { p.EventId, p.Sha256 }).IsUnique();
            entity.HasIndex(p => new { p.EventId, p.Status, p.UploadedAt });
        });
        modelBuilder.Entity<PhotoFaceEmbedding>(entity =>
        {
            entity.HasKey(face => face.Id);
            entity.Property(face => face.Vector).HasColumnType("real[]").IsRequired();
            entity.HasOne(face => face.Photo).WithMany().HasForeignKey(face => face.PhotoId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(face => new { face.PhotoId, face.FaceIndex }).IsUnique();
        });
        modelBuilder.Entity<PhotoStorageCleanupIssue>(entity =>
        {
            entity.HasKey(issue => issue.Id);
            entity.Property(issue => issue.FileName).HasMaxLength(255).IsRequired();
            entity.Property(issue => issue.StorageKey).HasMaxLength(512).IsRequired();
            entity.Property(issue => issue.Error).HasMaxLength(2000).IsRequired();
            entity.HasIndex(issue => new { issue.EventId, issue.CreatedAt });
        });
        modelBuilder.Entity<CloudinaryStorageSettings>(entity =>
        {
            entity.HasKey(settings => settings.Id);
            entity.Property(settings => settings.CloudName).HasMaxLength(128).IsRequired();
            entity.Property(settings => settings.ApiKey).HasMaxLength(256).IsRequired();
            entity.Property(settings => settings.EncryptedApiSecret).HasMaxLength(4096).IsRequired();
        });
        modelBuilder.Entity<PhotographerInvitation>(entity =>
        {
            entity.HasKey(invitation => invitation.Id);
            entity.Property(invitation => invitation.Email).HasMaxLength(256).IsRequired();
            entity.Property(invitation => invitation.TokenHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(invitation => invitation.TokenHash).IsUnique();
            entity.HasIndex(invitation => new { invitation.Email, invitation.ExpiresAt });
        });
        modelBuilder.Entity<PhotographerPositionAssignment>(entity =>
        {
            entity.HasKey(assignment => assignment.Id);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(assignment => assignment.PhotographerUserId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(assignment => assignment.Position).WithMany().HasForeignKey(assignment => assignment.PositionId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(assignment => assignment.AssignedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(assignment => new { assignment.PhotographerUserId, assignment.PositionId }).IsUnique();
        });
    }
}
