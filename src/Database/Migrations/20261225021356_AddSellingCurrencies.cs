using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Mkbj.Database.Migrations
{
    /// <inheritdoc />
    public partial class AddSellingCurrencies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                schema: "pricing",
                table: "currencies",
                columns: new[] { "id", "code", "is_enabled", "minor_units", "updated_at" },
                values: new object[,]
                {
                    { 36L, "AUD", true, 2, null },
                    { 124L, "CAD", true, 2, null },
                    { 360L, "IDR", true, 2, null },
                    { 458L, "MYR", true, 2, null },
                    { 752L, "SEK", true, 2, null },
                    { 949L, "TRY", true, 2, null }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                schema: "pricing",
                table: "currencies",
                keyColumn: "id",
                keyValue: 36L);

            migrationBuilder.DeleteData(
                schema: "pricing",
                table: "currencies",
                keyColumn: "id",
                keyValue: 124L);

            migrationBuilder.DeleteData(
                schema: "pricing",
                table: "currencies",
                keyColumn: "id",
                keyValue: 360L);

            migrationBuilder.DeleteData(
                schema: "pricing",
                table: "currencies",
                keyColumn: "id",
                keyValue: 458L);

            migrationBuilder.DeleteData(
                schema: "pricing",
                table: "currencies",
                keyColumn: "id",
                keyValue: 752L);

            migrationBuilder.DeleteData(
                schema: "pricing",
                table: "currencies",
                keyColumn: "id",
                keyValue: 949L);
        }
    }
}
