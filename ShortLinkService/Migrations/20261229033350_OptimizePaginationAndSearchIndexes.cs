using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShortLinkService.Migrations
{
    /// <inheritdoc />
    public partial class OptimizePaginationAndSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_ClickCount",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_CreatedAt",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_OwnerUserId",
                table: "ShortLinks");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_ClickCount_CreatedAt_Id_Covering",
                table: "ShortLinks",
                columns: new[] { "ClickCount", "CreatedAt", "Id" },
                descending: new bool[0])
                .Annotation("SqlServer:Include", new[] { "ShortCode", "IsActive", "OwnerUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_CreatedAt_Id_Covering",
                table: "ShortLinks",
                columns: new[] { "CreatedAt", "Id" },
                descending: new bool[0])
                .Annotation("SqlServer:Include", new[] { "IsActive", "OwnerUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_OwnerUserId_CreatedAt_Id_Covering",
                table: "ShortLinks",
                columns: new[] { "OwnerUserId", "CreatedAt", "Id" },
                descending: new[] { false, true, true })
                .Annotation("SqlServer:Include", new[] { "IsActive", "ClickCount" });

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_Title_Covering",
                table: "ShortLinks",
                column: "Title")
                .Annotation("SqlServer:Include", new[] { "CreatedAt", "ClickCount", "IsActive", "OwnerUserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_ClickCount_CreatedAt_Id_Covering",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_CreatedAt_Id_Covering",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_OwnerUserId_CreatedAt_Id_Covering",
                table: "ShortLinks");

            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_Title_Covering",
                table: "ShortLinks");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_ClickCount",
                table: "ShortLinks",
                column: "ClickCount");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_CreatedAt",
                table: "ShortLinks",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_OwnerUserId",
                table: "ShortLinks",
                column: "OwnerUserId");
        }
    }
}
