using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShortLinkService.Migrations
{
    /// <inheritdoc />
    public partial class AddOriginalHostIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OriginalHost",
                table: "ShortLinks",
                type: "nvarchar(255)",
                maxLength: 255,
                nullable: true);

            // Tự động điền OriginalHost (tên miền chuẩn hóa, chữ thường, bỏ www.) cho toàn bộ dữ liệu cũ theo từng lô 100.000 dòng
            migrationBuilder.Sql(@"
WHILE 1 = 1
BEGIN
    ;WITH Batch AS (
        SELECT TOP (100000) Id, OriginalUrl, OriginalHost
        FROM dbo.ShortLinks
        WHERE OriginalHost IS NULL AND CHARINDEX(N'://', OriginalUrl) > 0
    )
    UPDATE Batch
    SET OriginalHost =
        CASE
            WHEN LEFT(HostPart, 4) = N'www.' THEN SUBSTRING(HostPart, 5, 255)
            ELSE LEFT(HostPart, 255)
        END
    FROM Batch
    CROSS APPLY (
        SELECT SUBSTRING(Batch.OriginalUrl, CHARINDEX(N'://', Batch.OriginalUrl) + 3, 255) AS AfterScheme
    ) AS S1
    CROSS APPLY (
        SELECT LOWER(
            CASE
                WHEN PATINDEX(N'%[/?#:]%', S1.AfterScheme) > 1
                    THEN LEFT(S1.AfterScheme, PATINDEX(N'%[/?#:]%', S1.AfterScheme) - 1)
                ELSE S1.AfterScheme
            END
        ) AS HostPart
    ) AS S2;

    IF @@ROWCOUNT = 0 BREAK;
END
");

            migrationBuilder.CreateIndex(
                name: "IX_ShortLinks_OriginalHost_Covering",
                table: "ShortLinks",
                column: "OriginalHost")
                .Annotation("SqlServer:Include", new[] { "CreatedAt", "ClickCount", "IsActive", "OwnerUserId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ShortLinks_OriginalHost_Covering",
                table: "ShortLinks");

            migrationBuilder.DropColumn(
                name: "OriginalHost",
                table: "ShortLinks");
        }
    }
}
