using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace PokeArena.Core.Data;

/// <summary>The game database — the single source of truth (ADR-0001). Short-lived: one instance per unit of work.</summary>
public sealed class PokeArenaDb(DbContextOptions<PokeArenaDb> options) : DbContext(options)
{
    public DbSet<Trainer> Trainers => Set<Trainer>();

    public DbSet<Specimen> Specimens => Set<Specimen>();

    public DbSet<Battle> Battles => Set<Battle>();

    public DbSet<BattleParticipant> BattleParticipants => Set<BattleParticipant>();

    public DbSet<AchievementUnlock> AchievementUnlocks => Set<AchievementUnlock>();

    public DbSet<NpcBadge> NpcBadges => Set<NpcBadge>();

    public DbSet<Cooldown> Cooldowns => Set<Cooldown>();

    public DbSet<BossCooldownReduction> BossCooldownReductions => Set<BossCooldownReduction>();

    public DbSet<PublishQueueItem> PublishQueue => Set<PublishQueueItem>();

    public DbSet<StreamerChannel> StreamerChannels => Set<StreamerChannel>();

    public DbSet<TrainerProfileImage> ProfileImages => Set<TrainerProfileImage>();

    public DbSet<SeenSpecies> SeenSpecies => Set<SeenSpecies>();

    public static DbContextOptions<PokeArenaDb> Options(string connectionString) =>
        new DbContextOptionsBuilder<PokeArenaDb>().UseSqlite(connectionString).Options;

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite cannot compare or sort DateTimeOffset in queries; UTC ticks can.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
        configurationBuilder.Properties<Enum>().HaveConversion<string>().HaveMaxLength(32);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Trainer>(trainer =>
        {
            trainer.HasKey(t => t.TwitchUserId);
            trainer.Property(t => t.TwitchUserId).HasMaxLength(32);
            trainer.Property(t => t.DisplayName).HasMaxLength(64);
            trainer.Property(t => t.Login).HasMaxLength(64);
            trainer.HasIndex(t => t.Login);
            trainer.Property(t => t.ChatColor).HasMaxLength(7);
            trainer.HasMany(t => t.Specimens).WithOne(s => s.Trainer).HasForeignKey(s => s.TrainerId);
        });

        modelBuilder.Entity<Specimen>(specimen =>
        {
            specimen.HasIndex(s => s.TrainerId, "IX_Specimens_TrainerId");
            specimen.HasIndex(s => s.TrainerId, "IX_Specimens_OneStarterPerTrainer")
                .IsUnique()
                .HasFilter("\"IsStarter\" = 1");
        });

        modelBuilder.Entity<Battle>(battle =>
        {
            battle.HasIndex(b => b.FoughtAt);
            battle.Property(b => b.NpcId).HasMaxLength(32);
            battle.HasMany(b => b.Participants).WithOne().HasForeignKey(p => p.BattleId);
        });

        modelBuilder.Entity<BattleParticipant>(participant =>
        {
            participant.Property(p => p.TrainerId).HasMaxLength(32);
            participant.HasOne(p => p.Trainer).WithMany().HasForeignKey(p => p.TrainerId);
        });

        modelBuilder.Entity<AchievementUnlock>(unlock =>
        {
            unlock.HasKey(u => new { u.TrainerId, u.Threshold });
            unlock.Property(u => u.TrainerId).HasMaxLength(32);
            unlock.HasOne(u => u.Trainer).WithMany().HasForeignKey(u => u.TrainerId);
        });

        modelBuilder.Entity<NpcBadge>(badge =>
        {
            badge.HasKey(b => new { b.TrainerId, b.NpcId });
            badge.Property(b => b.TrainerId).HasMaxLength(32);
            badge.Property(b => b.NpcId).HasMaxLength(32);
            badge.HasOne(b => b.Trainer).WithMany().HasForeignKey(b => b.TrainerId);
        });

        modelBuilder.Entity<Cooldown>(cooldown =>
        {
            cooldown.HasKey(c => c.Key);
            cooldown.Property(c => c.Key).HasMaxLength(64);
        });

        modelBuilder.Entity<BossCooldownReduction>(reduction =>
        {
            reduction.HasKey(r => r.Id);
            reduction.Property(r => r.Id).ValueGeneratedNever();
        });

        modelBuilder.Entity<StreamerChannel>(channel =>
        {
            channel.HasKey(c => c.Id);
            channel.Property(c => c.Id).ValueGeneratedNever();
            channel.Property(c => c.TwitchUserId).HasMaxLength(32);
        });

        modelBuilder.Entity<PublishQueueItem>(item =>
        {
            item.HasKey(i => i.Path);
            item.Property(i => i.Path).HasMaxLength(128);
            item.Property(i => i.LastError).HasMaxLength(500);
            item.HasIndex(i => i.NextAttemptAt);
        });

        modelBuilder.Entity<TrainerProfileImage>(image =>
        {
            image.HasKey(i => i.TrainerId);
            image.Property(i => i.TrainerId).HasMaxLength(32);
            image.Property(i => i.ContentType).HasMaxLength(16);
            image.Property(i => i.SourceUrl).HasMaxLength(512);
            image.HasOne<Trainer>().WithOne().HasForeignKey<TrainerProfileImage>(i => i.TrainerId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SeenSpecies>(seen =>
        {
            seen.HasKey(s => new { s.TrainerId, s.SpeciesId });
            seen.Property(s => s.TrainerId).HasMaxLength(32);
            seen.HasOne<Trainer>().WithMany().HasForeignKey(s => s.TrainerId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        v => v.UtcTicks,
        v => new DateTimeOffset(v, TimeSpan.Zero));
}

/// <summary>Lets <c>dotnet ef</c> build the model without the desktop host.</summary>
internal sealed class DesignTimeDbFactory : IDesignTimeDbContextFactory<PokeArenaDb>
{
    public PokeArenaDb CreateDbContext(string[] args) => new(PokeArenaDb.Options("Data Source=design-time.db"));
}
