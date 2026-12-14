using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TenThousandHours.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFeedQuests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FeedQuests",
                columns: table => new
                {
                    TaskId = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    TraderName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    FactionName = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    GameMode = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    MapName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ObjectivesJson = table.Column<string>(type: "TEXT", nullable: false),
                    RequirementsJson = table.Column<string>(type: "TEXT", nullable: false),
                    RewardItemPageIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    RelatedItemPageIdsJson = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedQuests", x => x.TaskId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeedQuests");
        }
    }
}
