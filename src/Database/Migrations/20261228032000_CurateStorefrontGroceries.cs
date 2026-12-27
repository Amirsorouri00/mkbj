using Mkbj.Database.Catalog.Views;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Mkbj.Database.Migrations;

[DbContext(typeof(MkbjDbContext))]
[Migration("20261228032000_CurateStorefrontGroceries")]
public sealed class CurateStorefrontGroceries : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE catalog.storefront_source_exclusions (
                source_domain text NOT NULL,
                source_id text NOT NULL,
                PRIMARY KEY (source_domain, source_id)
            );

            -- Source IDs from the reviewed grocery demo with a duplicate listing or an
            -- unsuitable package image. The catalog records and their media remain in Backoffice.
            INSERT INTO catalog.storefront_source_exclusions (source_domain, source_id)
            SELECT 'openfoodfacts.org', source_id
            FROM unnest(ARRAY[
                '0819385023326', '0180626000162', '0180626000155', '0840121600334',
                '0835143011367', '0835143013255', '0881334017281', '0663505000229',
                '0851107003001', '0025500304199', '0025500000800', '0049000040869',
                '4589759821013', '0697068520115', '0074682107616', '0012000018800',
                '0850027702872', '0611269716467', '0070847024026', '0611269113570',
                '0611269003727', '0850027702889', '0850062639430', '0611269003123',
                '0099482550981', '00946629', '0039978033765', '0884912434944',
                '0099482479619', '0817670012673', '0099482479657', '0099482523381',
                '0039978049520', '0810090751184', '0039978013873', '0879890002995',
                '0028400055154', '0687456213057', '0009800800094', '0034000196173',
                '0044700103050', '4099100063684', '0810217650048', '0099482474867',
                '0655852008126', '0099482516512', '0038000138607', '0028400199988',
                '0013800103406', '0812689021524', '0031146013531', '0031146262441',
                '0078742077840', '0031146013524', '0031146014408', '0074401760412',
                '0031146150304', '0815074022830', '0046015178105', '0815074022496',
                '0850024735019', '0850024735026', '0856769006353', '0046015178167',
                '0850024735002', '0860001517514', '0078895142693', '0790874374160',
                '0700381171633'
            ]) AS reviewed(source_id);
            """);
        RecreateStorefrontViews(migrationBuilder, StorefrontViewSql.VariantV3);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        RecreateStorefrontViews(migrationBuilder, StorefrontViewSql.VariantV2);
        migrationBuilder.Sql("DROP TABLE catalog.storefront_source_exclusions");
    }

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
