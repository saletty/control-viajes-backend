using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Control_de_viajes.Migrations
{
    /// <inheritdoc />
    public partial class AddPhotoRequirementVersionAndEvidenceCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PhotoRequirementVersion",
                table: "Trips",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EvidenceCode",
                table: "TripPhotos",
                type: "text",
                nullable: true);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PhotoRequirementVersion",
                table: "Trips");

            migrationBuilder.DropColumn(
                name: "EvidenceCode",
                table: "TripPhotos");
        }
    }
}
