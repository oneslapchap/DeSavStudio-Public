using GameFactory.Library;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GameFactory.Storage;

internal sealed class LibraryDatabase(string databasePath) : DbContext
{
    internal const int ApplicationId = 0x44535653; // DSVS
    internal const int SchemaVersion = 1;

    public DbSet<GameVersion> Versions => Set<GameVersion>();
    public DbSet<GameReview> Reviews => Set<GameReview>();
    public DbSet<StudioDraft> Drafts => Set<StudioDraft>();
    public DbSet<SettingRow> Settings => Set<SettingRow>();
    public DbSet<GameAdRow> GameAds => Set<GameAdRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        options.UseSqlite(ConnectionString(databasePath, SqliteOpenMode.ReadWrite));
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<GameVersion>(version =>
        {
            version.ToTable("Versions");
            version.HasKey(row => row.Id);
            version.Property(row => row.Created).HasConversion(value => value.UtcTicks, value => new DateTimeOffset(value, TimeSpan.Zero));
            version.HasOne<GameVersion>().WithMany().HasForeignKey(row => row.ParentId).OnDelete(DeleteBehavior.Restrict);
            version.HasIndex(row => row.Created);
        });
        builder.Entity<GameReview>(review =>
        {
            review.ToTable("Reviews", table => table.HasCheckConstraint("CK_Reviews_Rating", "\"Rating\" BETWEEN 1 AND 10"));
            review.HasKey(row => row.VersionId);
            review.HasOne<GameVersion>().WithMany().HasForeignKey(row => row.VersionId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<StudioDraft>(draft =>
        {
            draft.ToTable("Drafts");
            draft.HasKey(row => row.Id);
            draft.Property(row => row.Created).HasConversion(value => value.UtcTicks, value => new DateTimeOffset(value, TimeSpan.Zero));
        });
        builder.Entity<SettingRow>().ToTable("Settings").HasKey(row => row.Id);
        builder.Entity<GameAdRow>().ToTable("GameAds").HasKey(row => row.GameId);
    }

    internal static string ConnectionString(string path, SqliteOpenMode mode) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = mode,
        ForeignKeys = true,
        Pooling = false
    }.ToString();

    internal sealed record SettingRow(int Id, string StudioName, string Publisher, string Autonomy,
        bool AdsDisabled, string ModelPreference)
    {
        public StudioSettings ToSettings() => new(StudioName, Publisher, Autonomy, AdsDisabled, ModelPreference);
    }

    internal sealed record GameAdRow(string GameId, bool Disabled);
}
