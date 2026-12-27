using Mkbj.Database.Catalog.Views;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Mkbj.Database.Migrations;

[DbContext(typeof(MkbjDbContext))]
[Migration("20261228022000_StorefrontUsdPrices")]
public sealed class StorefrontUsdPrices : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        RecreateStorefrontViews(migrationBuilder, StorefrontViewSql.VariantV2);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        RecreateStorefrontViews(migrationBuilder, StorefrontViewSql.VariantV1);

    private static void RecreateStorefrontViews(MigrationBuilder migrationBuilder, string variantView)
    {
        foreach (var view in StorefrontViewSql.RefreshOrder.Reverse())
        {
            migrationBuilder.Sql($"DROP MATERIALIZED VIEW {view}");
        }

        migrationBuilder.Sql(variantView);
        migrationBuilder.Sql(StorefrontViewSql.ProductV2);
        migrationBuilder.Sql(StorefrontViewSql.FacetsV1);
        migrationBuilder.Sql(StorefrontViewSql.HomeV2);
        migrationBuilder.Sql(StorefrontViewSql.IndexesV1);
    }
}
