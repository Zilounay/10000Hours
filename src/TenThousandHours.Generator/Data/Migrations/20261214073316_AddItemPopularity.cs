using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TenThousandHours.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddItemPopularity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "PopularityScore",
                table: "CatalogItems",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PopularityTier",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 20,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PopularityScore",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "PopularityTier",
                table: "CatalogItems");
        }
    }
}
