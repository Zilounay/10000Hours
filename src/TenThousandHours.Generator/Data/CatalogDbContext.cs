using Microsoft.EntityFrameworkCore;

namespace TenThousandHours.Data;

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<WikiSourcePage> WikiSourcePages => Set<WikiSourcePage>();
    public DbSet<WikiSkippedPage> WikiSkippedPages => Set<WikiSkippedPage>();
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<StatCategory> StatCategories => Set<StatCategory>();
    public DbSet<ItemStat> ItemStats => Set<ItemStat>();
    public DbSet<QuestRecord> QuestRecords => Set<QuestRecord>();
    public DbSet<FeedQuest> FeedQuests => Set<FeedQuest>();
    public DbSet<FeedRecord> FeedRecords => Set<FeedRecord>();
    public DbSet<ExtraImage> ExtraImages => Set<ExtraImage>();
    public DbSet<WikiSyncState> WikiSyncStates => Set<WikiSyncState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WikiSourcePage>(entity =>
        {
            entity.HasKey(page => page.PageId);
            entity.Property(page => page.PageId).ValueGeneratedNever();
            entity.HasIndex(page => new { page.NamespaceId, page.Title }).IsUnique();
            entity.Property(page => page.Title).HasMaxLength(300);
            entity.Property(page => page.CanonicalUrl).HasMaxLength(1000);
            entity.Property(page => page.EntityKind).HasMaxLength(40);
        });

        modelBuilder.Entity<WikiSkippedPage>(entity =>
        {
            entity.HasKey(page => page.PageId);
            entity.Property(page => page.PageId).ValueGeneratedNever();
            entity.Property(page => page.Title).HasMaxLength(300);
            entity.Property(page => page.Reason).HasMaxLength(60);
        });

        modelBuilder.Entity<CatalogItem>(entity =>
        {
            entity.HasKey(item => item.PageId);
            entity.Property(item => item.Name).HasMaxLength(300);
            entity.Property(item => item.ShortName).HasMaxLength(300);
            entity.Property(item => item.FeedShortName).HasMaxLength(300);
            entity.Property(item => item.IsActive).HasDefaultValue(true);
            entity.Property(item => item.CategoryKey).HasMaxLength(100);
            entity.Property(item => item.GameItemId).HasMaxLength(100);
            entity.HasIndex(item => item.GameItemId);
            entity.Property(item => item.ImageSourceUrl).HasMaxLength(2000);
            entity.Property(item => item.ImageStorageKey).HasMaxLength(500);
            entity.Property(item => item.ImageSource).HasMaxLength(20);
            entity.Property(item => item.ImageSourceFile).HasMaxLength(500);
            entity.Property(item => item.WikiIconFile).HasMaxLength(500);
            entity.Property(item => item.WikiImageFile).HasMaxLength(500);
            entity.Property(item => item.PopularityTier).HasConversion<string>().HasMaxLength(20);
            entity.HasOne(item => item.SourcePage)
                .WithOne()
                .HasForeignKey<CatalogItem>(item => item.PageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StatCategory>(entity =>
        {
            entity.HasKey(category => category.Key);
            entity.Property(category => category.Key).HasMaxLength(120);
            entity.Property(category => category.DisplayName).HasMaxLength(200);
            entity.Property(category => category.ValueKind).HasMaxLength(40);
            entity.Property(category => category.CanonicalUnit).HasMaxLength(80);
            entity.Property(category => category.ComparisonMode).HasMaxLength(40);
        });

        modelBuilder.Entity<ItemStat>(entity =>
        {
            entity.Property(stat => stat.StatCategoryKey).HasMaxLength(120);
            entity.Property(stat => stat.Unit).HasMaxLength(80);
            entity.Property(stat => stat.ContextKey).HasMaxLength(500);
            entity.HasIndex(stat => new
            {
                stat.ItemPageId,
                stat.StatCategoryKey,
                stat.ContextKey
            }).IsUnique();
            entity.HasOne(stat => stat.Item)
                .WithMany()
                .HasForeignKey(stat => stat.ItemPageId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(stat => stat.StatCategory)
                .WithMany()
                .HasForeignKey(stat => stat.StatCategoryKey)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<QuestRecord>(entity =>
        {
            entity.HasKey(quest => quest.PageId);
            entity.Property(quest => quest.Name).HasMaxLength(300);
            entity.HasOne(quest => quest.SourcePage)
                .WithOne()
                .HasForeignKey<QuestRecord>(quest => quest.PageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FeedQuest>(entity =>
        {
            entity.HasKey(quest => quest.TaskId);
            entity.Property(quest => quest.TaskId).HasMaxLength(60);
            entity.Property(quest => quest.Name).HasMaxLength(300);
            entity.Property(quest => quest.TraderName).HasMaxLength(100);
            entity.Property(quest => quest.FactionName).HasMaxLength(20);
            entity.Property(quest => quest.GameMode).HasMaxLength(40);
            entity.Property(quest => quest.MapName).HasMaxLength(100);
        });

        modelBuilder.Entity<FeedRecord>(entity =>
        {
            entity.HasKey(record => new { record.Kind, record.Key });
            entity.Property(record => record.Kind).HasMaxLength(40);
            entity.Property(record => record.Key).HasMaxLength(200);
        });

        modelBuilder.Entity<ExtraImage>(entity =>
        {
            entity.HasKey(image => image.Key);
            entity.Property(image => image.Key).HasMaxLength(100);
            entity.Property(image => image.SourceUrl).HasMaxLength(2000);
            entity.Property(image => image.StorageKey).HasMaxLength(500);
        });

        modelBuilder.Entity<WikiSyncState>(entity =>
        {
            entity.HasKey(state => state.Key);
            entity.Property(state => state.Key).HasMaxLength(100);
        });
    }
}
