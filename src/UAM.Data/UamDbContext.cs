using Microsoft.EntityFrameworkCore;
using UAM.Data.Entities;

namespace UAM.Data;

public sealed class UamDbContext : DbContext
{
    public UamDbContext(DbContextOptions<UamDbContext> options)
        : base(options)
    {
    }

    public DbSet<TrainingSessionEntity> Sessions => Set<TrainingSessionEntity>();

    public DbSet<TrainingObservationEntity> Observations =>
        Set<TrainingObservationEntity>();

    public DbSet<RecommendationEntity> Recommendations =>
        Set<RecommendationEntity>();

    public DbSet<ApprovedProfileEntity> ApprovedProfiles =>
        Set<ApprovedProfileEntity>();

    public DbSet<ProfileRevisionEntity> ProfileRevisions =>
        Set<ProfileRevisionEntity>();

    public DbSet<ImportRecordEntity> ImportRecords =>
        Set<ImportRecordEntity>();

    public DbSet<TransformationRunEntity> TransformationRuns =>
        Set<TransformationRunEntity>();

    public DbSet<GameFeedbackProfileEntity> GameFeedbackProfiles =>
        Set<GameFeedbackProfileEntity>();

    public DbSet<GameFeedbackRunEntity> GameFeedbackRuns =>
        Set<GameFeedbackRunEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var session = modelBuilder.Entity<TrainingSessionEntity>();
        session.ToTable("TrainingSessions");
        session.HasKey(x => new { x.SessionId, x.GameId });
        session.Property(x => x.SessionId).HasMaxLength(200);
        session.Property(x => x.GameId).HasMaxLength(200);
        session.Property(x => x.ScenarioId).HasMaxLength(200);
        session.Property(x => x.ParticipantId).HasMaxLength(100);
        session.Property(x => x.StudyId).HasMaxLength(100);
        session.HasIndex(x => x.LastObservationUtc);
        session.HasIndex(x => x.GameId);

        var observation = modelBuilder.Entity<TrainingObservationEntity>();
        observation.ToTable("TrainingObservations");
        observation.HasKey(x => x.Id);
        observation.Property(x => x.SessionId).HasMaxLength(200);
        observation.Property(x => x.GameId).HasMaxLength(200);
        observation.Property(x => x.ScenarioId).HasMaxLength(200);
        observation.Property(x => x.ParticipantId).HasMaxLength(100);
        observation.Property(x => x.MovementKind).HasConversion<int>();
        observation.Property(x => x.Condition).HasConversion<int>();
        observation.Property(x => x.StudyPhase).HasConversion<int>();
        observation.Property(x => x.GainsHash).HasMaxLength(64);
        observation.Property(x => x.StudyId).HasMaxLength(100);
        observation.Property(x => x.ExclusionReason).HasMaxLength(100);
        observation.HasIndex(x => new { x.SessionId, x.GameId });
        observation.HasIndex(x => new { x.GameId, x.TimestampUtc });
        observation.HasIndex(x => new { x.Condition, x.StudyPhase });
        observation.HasIndex(x => new { x.SessionId, x.BlockIndex });
        observation
            .HasOne(x => x.Session)
            .WithMany(x => x.Observations)
            .HasForeignKey(x => new { x.SessionId, x.GameId })
            .OnDelete(DeleteBehavior.Cascade);

        var recommendation = modelBuilder.Entity<RecommendationEntity>();
        recommendation.ToTable("Recommendations");
        recommendation.HasKey(x => x.Id);
        recommendation.Property(x => x.Id).HasMaxLength(64);
        recommendation.Property(x => x.GameId).HasMaxLength(200);
        recommendation.Property(x => x.Status).HasConversion<int>();
        recommendation.Property(x => x.Reason).HasMaxLength(1000);
        recommendation.HasIndex(x => new { x.GameId, x.Status });
        recommendation.HasIndex(x => x.StoredAtUtc);

        var approvedProfile = modelBuilder.Entity<ApprovedProfileEntity>();
        approvedProfile.ToTable("ApprovedProfiles");
        approvedProfile.HasKey(x => x.Id);
        approvedProfile.Property(x => x.Id).HasMaxLength(64);
        approvedProfile.Property(x => x.GameId).HasMaxLength(200);
        approvedProfile.Property(x => x.RecommendationId).HasMaxLength(64);
        approvedProfile.Property(x => x.ApprovedBy).HasMaxLength(200);
        approvedProfile.HasIndex(x => x.GameId);
        approvedProfile.HasIndex(x => x.ApprovedAtUtc);

        var profileRevision = modelBuilder.Entity<ProfileRevisionEntity>();
        profileRevision.ToTable("ProfileRevisions");
        profileRevision.HasKey(x => x.Id);
        profileRevision.Property(x => x.Id).HasMaxLength(64);
        profileRevision.Property(x => x.GameId).HasMaxLength(200);
        profileRevision.Property(x => x.SourceProfileId).HasMaxLength(64);
        profileRevision.Property(x => x.RecommendationId).HasMaxLength(64);
        profileRevision.Property(x => x.Actor).HasMaxLength(200);
        profileRevision.Property(x => x.Reason).HasMaxLength(100);
        profileRevision.HasIndex(x => x.GameId);
        profileRevision.HasIndex(x => x.CreatedAtUtc);

        var importRecord = modelBuilder.Entity<ImportRecordEntity>();
        importRecord.ToTable("ImportRecords");
        importRecord.HasKey(x => x.Id);
        importRecord.Property(x => x.Id).HasMaxLength(64);
        importRecord.Property(x => x.Provider).HasMaxLength(200);
        importRecord.Property(x => x.SourceSessionId).HasMaxLength(200);
        importRecord.Property(x => x.StudyId).HasMaxLength(100);
        importRecord.Property(x => x.Condition).HasConversion<int>();
        importRecord.Property(x => x.StudyPhase).HasConversion<int>();
        importRecord.Property(x => x.ContentHash).HasMaxLength(64);
        importRecord.Property(x => x.CaptureMethod).HasMaxLength(100);
        importRecord
            .HasIndex(x => new
            {
                x.Provider,
                x.SourceSessionId,
                x.Condition,
                x.StudyPhase,
                x.IsReturnToBaseline,
                x.BlockIndex,
                x.ContentHash
            })
            .IsUnique();
        importRecord.HasIndex(x => x.ContentHash);
        importRecord.HasIndex(x => x.LastImportedAtUtc);

        var transformationRun = modelBuilder.Entity<TransformationRunEntity>();
        transformationRun.ToTable("TransformationRuns");
        transformationRun.HasKey(x => x.Id);
        transformationRun.Property(x => x.Id).HasMaxLength(64);
        transformationRun.Property(x => x.ApplicationBoundary).HasMaxLength(500);
        transformationRun.Property(x => x.SchemaVersion).HasMaxLength(16);
        transformationRun.HasIndex(x => x.StartedAtUtc);

        var gameFeedbackProfile =
            modelBuilder.Entity<GameFeedbackProfileEntity>();
        gameFeedbackProfile.ToTable("GameFeedbackProfiles");
        gameFeedbackProfile.HasKey(x => x.Id);
        gameFeedbackProfile.Property(x => x.Id).HasMaxLength(64);
        gameFeedbackProfile.Property(x => x.GameId).HasMaxLength(200);
        gameFeedbackProfile.Property(x => x.Boundary).HasMaxLength(500);
        gameFeedbackProfile.Property(x => x.Platform).HasMaxLength(40);
        gameFeedbackProfile.HasIndex(x => x.GameId);
        gameFeedbackProfile.HasIndex(x => x.UpdatedAtUtc);

        var gameFeedbackRun = modelBuilder.Entity<GameFeedbackRunEntity>();
        gameFeedbackRun.ToTable("GameFeedbackRuns");
        gameFeedbackRun.HasKey(x => x.Id);
        gameFeedbackRun.Property(x => x.Id).HasMaxLength(64);
        gameFeedbackRun.Property(x => x.TransformationRunId).HasMaxLength(64);
        gameFeedbackRun.Property(x => x.ProfileId).HasMaxLength(64);
        gameFeedbackRun.Property(x => x.GameId).HasMaxLength(200);
        gameFeedbackRun.Property(x => x.SchemaVersion).HasMaxLength(16);
        gameFeedbackRun.HasIndex(x => x.StartedAtUtc);
        gameFeedbackRun.HasIndex(x => x.TransformationRunId);
    }
}
