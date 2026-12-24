using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GameShot.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddProductIgdbId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "IgdbId",
                table: "Products",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Products_IgdbId",
                table: "Products",
                column: "IgdbId",
                unique: true,
                filter: "[IgdbId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_IgdbId",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "IgdbId",
                table: "Products");
        }
    }
}
