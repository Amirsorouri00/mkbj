using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Mkbj.Database.Migrations;

[DbContext(typeof(MkbjDbContext))]
[Migration("20261228033500_ReenableLegacySellingCurrencies")]
public sealed class ReenableLegacySellingCurrencies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- The fixed-USD preview disabled these four currencies as a group. Restore that
        -- configuration while keeping individual currency selections in other catalogs.
        UPDATE pricing.currencies
        SET is_enabled = true
        WHERE code IN ('AED', 'EUR', 'GBP', 'SGD')
          AND NOT EXISTS (
              SELECT 1 FROM pricing.currencies
              WHERE code IN ('AED', 'EUR', 'GBP', 'SGD') AND is_enabled
          );
        """);

    // Selling-currency preferences can be changed independently after this migration.
    // Rolling back application code must not overwrite those selections.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
