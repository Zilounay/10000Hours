using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TenThousandHours.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddItemFeedShortName : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FeedShortName",
                table: "CatalogItems",
                type: "TEXT",
                maxLength: 300,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FeedShortName",
                table: "CatalogItems");
        }
    }
}
