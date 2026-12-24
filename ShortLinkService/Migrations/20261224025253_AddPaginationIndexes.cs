using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShortLinkService.Migrations
{
    /// <inheritdoc />
    public partial class AddPaginationIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_ClickCount",
                table: "ShortLinks",
                column: "ClickCount");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_CreatedAt",
                table: "ShortLinks",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_IsActive",
                table: "ShortLinks",
                column: "IsActive");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_ClickCount",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_CreatedAt",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_IsActive",
                table: "ShortLinks");
        }
    }
}
