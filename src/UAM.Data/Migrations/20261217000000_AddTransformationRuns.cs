using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UAM.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddTransformationRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TransformationRuns",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    StartedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    EndedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ApplicationBoundary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    SchemaVersion = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    SummaryJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransformationRuns", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TransformationRuns_StartedAtUtc",
                table: "TransformationRuns",
                column: "StartedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TransformationRuns");
        }
    }
}
