using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GameShot.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductShowCaseFrame : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ShowCaseFrame",
                table: "Products",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // 이미 IGDB에서 가져온 상품은 평평한 표지라서 켜 둔다
            migrationBuilder.Sql("UPDATE [Products] SET [ShowCaseFrame] = 1 WHERE [IgdbId] IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ShowCaseFrame",
                table: "Products");
        }
    }
}
