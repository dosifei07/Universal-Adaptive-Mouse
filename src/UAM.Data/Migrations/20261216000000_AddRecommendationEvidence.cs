using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace UAM.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRecommendationEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "EvidenceJson",
                table: "Recommendations",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EvidenceJson",
                table: "Recommendations");
        }
    }
}
