using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UAM.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ApprovedProfiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    RecommendationId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ProfileJson = table.Column<string>(type: "TEXT", nullable: false),
                    ApprovedBy = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ApprovedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsManuallyEdited = table.Column<bool>(type: "INTEGER", nullable: false),
                    GainBasis = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApprovedProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ImportRecords",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    SourceSessionId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Condition = table.Column<int>(type: "INTEGER", nullable: false),
                    StudyPhase = table.Column<int>(type: "INTEGER", nullable: false),
                    IsReturnToBaseline = table.Column<bool>(type: "INTEGER", nullable: false),
                    BlockIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    StudyId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    GainWindowMilliseconds = table.Column<double>(type: "REAL", nullable: true),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CaptureMethod = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ObservationCount = table.Column<int>(type: "INTEGER", nullable: false),
                    FirstImportedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastImportedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ImportCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProfileRevisions",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ProfileJson = table.Column<string>(type: "TEXT", nullable: false),
                    SourceProfileId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    RecommendationId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    IsManuallyEdited = table.Column<bool>(type: "INTEGER", nullable: false),
                    GainBasis = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProfileRevisions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Recommendations",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActionable = table.Column<bool>(type: "INTEGER", nullable: false),
                    RequiresApproval = table.Column<bool>(type: "INTEGER", nullable: false),
                    Confidence = table.Column<double>(type: "REAL", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    ProposedProfileJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StoredAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DecidedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DecisionNote = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recommendations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TrainingSessions",
                columns: table => new
                {
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ScenarioId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ParticipantId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    StudyId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    GainWindowMilliseconds = table.Column<double>(type: "REAL", nullable: true),
                    FirstObservationUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastObservationUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ObservationCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrainingSessions", x => new { x.SessionId, x.GameId });
                });

            migrationBuilder.CreateTable(
                name: "TrainingObservations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SessionId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ScenarioId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ParticipantId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    TimestampUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DirectionDegrees = table.Column<double>(type: "REAL", nullable: false),
                    SpeedPixelsPerSecond = table.Column<double>(type: "REAL", nullable: false),
                    SignedErrorRatio = table.Column<double>(type: "REAL", nullable: false),
                    AcquisitionTimeMs = table.Column<double>(type: "REAL", nullable: false),
                    Hit = table.Column<bool>(type: "INTEGER", nullable: false),
                    MovementKind = table.Column<int>(type: "INTEGER", nullable: false),
                    Condition = table.Column<int>(type: "INTEGER", nullable: false),
                    StudyPhase = table.Column<int>(type: "INTEGER", nullable: false),
                    IsReturnToBaseline = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsWarmUp = table.Column<bool>(type: "INTEGER", nullable: false),
                    BlockIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    TrialIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    AppliedGainsJson = table.Column<string>(type: "TEXT", nullable: true),
                    GainsHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    RandomSeed = table.Column<long>(type: "INTEGER", nullable: true),
                    LatinSquareRow = table.Column<int>(type: "INTEGER", nullable: true),
                    StudyId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    GainWindowMilliseconds = table.Column<double>(type: "REAL", nullable: true),
                    ExclusionReason = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    TargetDistancePixels = table.Column<double>(type: "REAL", nullable: true),
                    TargetDiameterPixels = table.Column<double>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrainingObservations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TrainingObservations_TrainingSessions_SessionId_GameId",
                        columns: x => new { x.SessionId, x.GameId },
                        principalTable: "TrainingSessions",
                        principalColumns: new[] { "SessionId", "GameId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApprovedProfiles_ApprovedAtUtc",
                table: "ApprovedProfiles",
                column: "ApprovedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ApprovedProfiles_GameId",
                table: "ApprovedProfiles",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportRecords_ContentHash",
                table: "ImportRecords",
                column: "ContentHash");

            migrationBuilder.CreateIndex(
                name: "IX_ImportRecords_LastImportedAtUtc",
                table: "ImportRecords",
                column: "LastImportedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ImportRecords_Provider_SourceSessionId_Condition_StudyPhase_IsReturnToBaseline_BlockIndex_ContentHash",
                table: "ImportRecords",
                columns: new[] { "Provider", "SourceSessionId", "Condition", "StudyPhase", "IsReturnToBaseline", "BlockIndex", "ContentHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProfileRevisions_CreatedAtUtc",
                table: "ProfileRevisions",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ProfileRevisions_GameId",
                table: "ProfileRevisions",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_GameId_Status",
                table: "Recommendations",
                columns: new[] { "GameId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Recommendations_StoredAtUtc",
                table: "Recommendations",
                column: "StoredAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingObservations_Condition_StudyPhase",
                table: "TrainingObservations",
                columns: new[] { "Condition", "StudyPhase" });

            migrationBuilder.CreateIndex(
                name: "IX_TrainingObservations_GameId_TimestampUtc",
                table: "TrainingObservations",
                columns: new[] { "GameId", "TimestampUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TrainingObservations_SessionId_BlockIndex",
                table: "TrainingObservations",
                columns: new[] { "SessionId", "BlockIndex" });

            migrationBuilder.CreateIndex(
                name: "IX_TrainingObservations_SessionId_GameId",
                table: "TrainingObservations",
                columns: new[] { "SessionId", "GameId" });

            migrationBuilder.CreateIndex(
                name: "IX_TrainingSessions_GameId",
                table: "TrainingSessions",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingSessions_LastObservationUtc",
                table: "TrainingSessions",
                column: "LastObservationUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApprovedProfiles");

            migrationBuilder.DropTable(
                name: "ImportRecords");

            migrationBuilder.DropTable(
                name: "ProfileRevisions");

            migrationBuilder.DropTable(
                name: "Recommendations");

            migrationBuilder.DropTable(
                name: "TrainingObservations");

            migrationBuilder.DropTable(
                name: "TrainingSessions");
        }
    }
}
