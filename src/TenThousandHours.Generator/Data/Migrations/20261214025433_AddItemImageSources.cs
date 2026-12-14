using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TenThousandHours.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddItemImageSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ImageFilesRevisionId",
                table: "CatalogItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImageSource",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImageSourceFile",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WikiIconFile",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WikiImageFile",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 500,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImageFilesRevisionId",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "ImageSource",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "ImageSourceFile",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "WikiIconFile",
                table: "CatalogItems");

            migrationBuilder.DropColumn(
                name: "WikiImageFile",
                table: "CatalogItems");
        }
    }
}
