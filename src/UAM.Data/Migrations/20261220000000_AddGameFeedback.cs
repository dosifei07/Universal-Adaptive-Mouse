using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UAM.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddGameFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GameFeedbackProfiles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Boundary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Platform = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProfileJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameFeedbackProfiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "GameFeedbackRuns",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TransformationRunId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ProfileId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    GameId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    SchemaVersion = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameFeedbackRuns", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameFeedbackProfiles_GameId",
                table: "GameFeedbackProfiles",
                column: "GameId");

            migrationBuilder.CreateIndex(
                name: "IX_GameFeedbackProfiles_UpdatedAtUtc",
                table: "GameFeedbackProfiles",
                column: "UpdatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_GameFeedbackRuns_StartedAtUtc",
                table: "GameFeedbackRuns",
                column: "StartedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_GameFeedbackRuns_TransformationRunId",
                table: "GameFeedbackRuns",
                column: "TransformationRunId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameFeedbackProfiles");

            migrationBuilder.DropTable(
                name: "GameFeedbackRuns");
        }
    }
}
