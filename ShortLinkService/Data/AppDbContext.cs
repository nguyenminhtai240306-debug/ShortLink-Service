using Microsoft.EntityFrameworkCore;
using ShortLinkService.Entities;

namespace ShortLinkService.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<ShortLink> ShortLinks => Set<ShortLink>();
    public DbSet<ClickLog> ClickLogs => Set<ClickLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.Username)
                .IsRequired()
                .HasMaxLength(50);

            entity.HasIndex(e => e.Username)
                .IsUnique();

            entity.Property(e => e.Email)
                .IsRequired()
                .HasMaxLength(150);

            entity.HasIndex(e => e.Email)
                .IsUnique();

            entity.Property(e => e.PasswordHash)
                .IsRequired()
                .HasMaxLength(256);

            entity.Property(e => e.Role)
                .IsRequired()
                .HasMaxLength(20)
                .HasDefaultValue(UserRoles.User);

            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("GETUTCDATE()");
        });

        modelBuilder.Entity<ShortLink>(entity =>
        {
            entity.ToTable("ShortLinks");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.ShortCode)
                .IsRequired()
                .HasMaxLength(40);

            entity.HasIndex(e => e.ShortCode)
                .IsUnique();

            entity.Property(e => e.OriginalUrl)
                .IsRequired()
                .HasMaxLength(2048);

            entity.Property(e => e.OriginalHost)
                .HasMaxLength(255);

            entity.Property(e => e.Title)
                .HasMaxLength(200);

            entity.Property(e => e.ClickCount)
                .HasDefaultValue(0);

            entity.Property(e => e.IsActive)
                .HasDefaultValue(true);

            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("GETUTCDATE()");

            // Composite Covering Indexes tối ưu phân trang (Deferred Join), sắp xếp, KPI và tìm kiếm trên hàng triệu bản ghi
            entity.HasIndex(e => new { e.CreatedAt, e.Id })
                .IsDescending(true, true)
                .IncludeProperties(e => new { e.IsActive, e.OwnerUserId })
                .HasDatabaseName("IX_ShortLinks_CreatedAt_Id_Covering");

            entity.HasIndex(e => new { e.ClickCount, e.CreatedAt, e.Id })
                .IsDescending(true, true, true)
                .IncludeProperties(e => new { e.ShortCode, e.IsActive, e.OwnerUserId })
                .HasDatabaseName("IX_ShortLinks_ClickCount_CreatedAt_Id_Covering");

            entity.HasIndex(e => new { e.OwnerUserId, e.CreatedAt, e.Id })
                .IsDescending(false, true, true)
                .IncludeProperties(e => new { e.IsActive, e.ClickCount })
                .HasDatabaseName("IX_ShortLinks_OwnerUserId_CreatedAt_Id_Covering");

            entity.HasIndex(e => e.Title)
                .IncludeProperties(e => new { e.CreatedAt, e.ClickCount, e.IsActive, e.OwnerUserId })
                .HasDatabaseName("IX_ShortLinks_Title_Covering");

            entity.HasIndex(e => e.OriginalHost)
                .IncludeProperties(e => new { e.CreatedAt, e.ClickCount, e.IsActive, e.OwnerUserId })
                .HasDatabaseName("IX_ShortLinks_OriginalHost_Covering");

            entity.HasIndex(e => e.IsActive);

            entity.HasOne(e => e.OwnerUser)
                .WithMany(u => u.ShortLinks)
                .HasForeignKey(e => e.OwnerUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ClickLog>(entity =>
        {
            entity.ToTable("ClickLogs");

            entity.HasKey(e => e.Id);

            entity.Property(e => e.ClickedAt)
                .HasDefaultValueSql("GETUTCDATE()");

            entity.Property(e => e.IpAddress)
                .HasMaxLength(64);

            entity.Property(e => e.UserAgent)
                .HasMaxLength(512);

            entity.Property(e => e.Referer)
                .HasMaxLength(1024);

            entity.HasIndex(e => new { e.ShortLinkId, e.ClickedAt });

            entity.HasOne(e => e.ShortLink)
                .WithMany(s => s.ClickLogs)
                .HasForeignKey(e => e.ShortLinkId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }
}
