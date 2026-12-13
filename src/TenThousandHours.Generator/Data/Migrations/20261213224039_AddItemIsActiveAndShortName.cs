using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TenThousandHours.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddItemIsActiveAndShortName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "CatalogItems",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<string>(
                name: "ShortName",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "ShortName",
                table: "CatalogItems");
        }
    }
}
