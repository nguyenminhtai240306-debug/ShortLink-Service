using Microsoft.EntityFrameworkCore;
using ShortLinkService.Entities;

namespace ShortLinkService.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options)
    {
    }

    public DbSet<ShortLink> ShortLinks => Set<ShortLink>();
    public DbSet<ClickLog> ClickLogs => Set<ClickLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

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

            entity.Property(e => e.Title)
                .HasMaxLength(200);

            entity.Property(e => e.ClickCount)
                .HasDefaultValue(0);

            entity.Property(e => e.IsActive)
                .HasDefaultValue(true);

            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("GETUTCDATE()");

            // Index hỗ trợ phân trang, lọc trạng thái và sắp xếp nhanh trên hàng triệu bản ghi
            entity.HasIndex(e => e.CreatedAt);
            entity.HasIndex(e => e.ClickCount);
            entity.HasIndex(e => e.IsActive);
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
