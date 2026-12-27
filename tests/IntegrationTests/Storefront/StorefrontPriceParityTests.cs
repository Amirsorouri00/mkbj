using AwesomeAssertions;
using Mkbj.Domain.Common;
using Mkbj.IntegrationTests.Support;
using Mkbj.Modules.Catalog.Adapter.Outbound.Storefront;
using Mkbj.Modules.Pricing.Application.Fx.Ports.Inbound;
using Mkbj.Modules.Pricing.Application.Fx.Ports.Outbound;
using Mkbj.Modules.Pricing.Application.Prices.Ports.Inbound;
using Mkbj.Modules.Pricing.Application.Prices.Ports.Outbound;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Mkbj.IntegrationTests.Storefront;

/// <summary>
/// The storefront view and <see cref="IPriceQuotePort"/> must agree, to the minor unit.
/// </summary>
/// <remarks>
/// They are two implementations of one rule — one in SQL, one in C# — so nothing but a test keeps
/// them together. A listing that advertises a price the cart then changes is the failure this
/// guards against, and a cent is enough to be noticed.
/// <para>
/// A failure here is a bug in the view SQL or in the resolved-rate projection, never in the test.
/// </para>
/// </remarks>
[Collection(PostgresSuite.Name)]
public sealed class StorefrontPriceParityTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task View_Prices_Equal_Live_Quotes_For_Every_Currency()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        long[] variants = [scenario.P1Red, scenario.P1Blue, scenario.P2Variant];

        await AssertParityAsync(services, variants);

        // An override on one variant in one currency: the view must switch that row to Override
        // and leave every other row converting.
        Succeeded(await services.GetRequiredService<IPricingAdminService>()
            .SetCurrencyOverrideAsync(scenario.P1Red, "SGD", 9999, scenario.Staff, Ct));

        await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

        await AssertParityAsync(services, variants);
    }

    [Fact]
    public async Task Usd_Prices_Convert_To_Eur_With_Ecb_When_A_Newer_Demo_Rate_Exists()
    {
        var clock = new MutableClock();
        using var factory = fixture.CreateFactory(
            configureServices: services => services.AddSingleton<IClock>(clock));
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        var rates = services.GetRequiredService<IFxRateRepository>();
        var publishedRate = (await rates.GetLatestPerPairAsync(Ct))
            .Single(rate => rate.Base == "EUR" && rate.Quote == "USD");
        publishedRate.Provider.Should().Be("ecb");

        clock.Advance(TimeSpan.FromSeconds(1));
        var legacy = await services.GetRequiredService<IFxRefreshService>().IngestAsync(
            new FxProviderBatch("seed-demo", DateOnly.FromDateTime(clock.UtcNow.UtcDateTime),
                [new FxQuote("USD", 2m)]),
            Ct);
        Succeeded(legacy);
        legacy.Value.Should().Be(1);

        await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

        var quoted = (await services.GetRequiredService<IPriceQuotePort>()
            .QuoteStorefrontAsync([scenario.P1Red], "EUR", clock.UtcNow, Ct)).Value![scenario.P1Red];
        var expectedMinor = (long)decimal.Round(2000m / publishedRate.Rate, 0, MidpointRounding.ToEven);
        var snapshot = quoted.Fx!;

        quoted.ReferenceMinor.Should().Be(expectedMinor);
        quoted.Source.Should().Be(PriceSource.Fx);
        snapshot.FxRateId.Should().Be(publishedRate.Id);
        snapshot.Provenance.Should().Be("ecb");
        (await ViewPricesAsync(scenario.P1Red, "EUR")).Should().Equal(expectedMinor);
    }

    [Theory]
    // 137.5 rounds to 138 — up, to the even hundred — and 162.5 rounds to 162, down, for the same
    // reason. Postgres' own round() is half-away-from-zero and would give 163 for the second.
    [InlineData("1.1000000000", 138L)]
    [InlineData("1.3000000000", 162L)]
    public async Task Half_Even_Rounding_Agrees_Between_View_And_Quote(string rate, long expected)
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        var admin = services.GetRequiredService<IPricingAdminService>();

        // 1.25 EUR is 125 minor units, so the conversion lands exactly on a half.
        Succeeded(await admin.SetVariantPriceAsync(scenario.P2Variant, 125, "EUR", scenario.Staff, Ct));
        Succeeded(await admin.SetFxOverrideAsync(
            "EUR", "USD", decimal.Parse(rate, System.Globalization.CultureInfo.InvariantCulture),
            null, scenario.Super, Ct));

        try
        {
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

            var quoted = (await services.GetRequiredService<IPriceQuotePort>()
                .QuoteStorefrontAsync([scenario.P2Variant], "USD", DateTimeOffset.UtcNow, Ct))
                .Value![scenario.P2Variant];

            quoted.ReferenceMinor.Should().Be(expected);
            (await ViewPricesAsync(scenario.P2Variant, "USD")).Should().Equal(expected);
        }
        finally
        {
            // The fixture's database is shared, and an FX override moves every EUR price in it.
            Succeeded(await admin.ClearFxOverrideAsync("EUR", "USD", scenario.Super, Ct));
        }
    }

    [Fact]
    public async Task Storefront_Converts_From_Displayed_Usd_For_A_Non_Usd_Reference()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        var admin = services.GetRequiredService<IPricingAdminService>();
        var quotes = services.GetRequiredService<IPriceQuotePort>();

        Succeeded(await admin.SetVariantPriceAsync(scenario.P2Variant, 125, "EUR", scenario.Staff, Ct));
        Succeeded(await admin.SetFxOverrideAsync("EUR", "USD", 1.1m, null, scenario.Super, Ct));
        try
        {
            Succeeded(await admin.SetFxOverrideAsync("USD", "EUR", 0.91m, null, scenario.Super, Ct));
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

            var now = DateTimeOffset.UtcNow;
            var usd = (await quotes.QuoteStorefrontAsync([scenario.P2Variant], "USD", now, Ct))
                .Value![scenario.P2Variant];
            var eur = (await quotes.QuoteStorefrontAsync([scenario.P2Variant], "EUR", now, Ct))
                .Value![scenario.P2Variant];
            var partner = (await quotes.QuoteAsync([scenario.P2Variant], "EUR", now, Ct))
                .Value![scenario.P2Variant];

            // 125 × 1.1 = 137.5, rounded to 138 USD cents.
            // 138 × 0.91 = 125.58, rounded to 126 EUR cents.
            usd.ReferenceMinor.Should().Be(138);
            eur.ReferenceMinor.Should().Be(126);
            eur.Fx!.Base.Should().Be("USD");
            (await ViewPricesAsync(scenario.P2Variant, "USD")).Should().Equal(138L);
            (await ViewPricesAsync(scenario.P2Variant, "EUR")).Should().Equal(126L);
            partner.ReferenceMinor.Should().Be(125);
            partner.Source.Should().Be(PriceSource.Base);
        }
        finally
        {
            Succeeded(await admin.ClearFxOverrideAsync("USD", "EUR", scenario.Super, Ct));
            Succeeded(await admin.ClearFxOverrideAsync("EUR", "USD", scenario.Super, Ct));
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);
        }
    }

    [Fact]
    public async Task Stale_Rate_Drops_Converted_Prices_After_Reprojection()
    {
        var clock = new MutableClock();
        using var factory = fixture.CreateFactory(new Dictionary<string, string?> { ["Fx:MaxRateAge"] = "3.00:00:00" },
            configureServices: services => services.AddSingleton<IClock>(clock));
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var scenario = await StorefrontScenario.CreateAsync(services, Ct);

        // Past Fx:MaxRateAge, so every rate ingested by the scenario is too old to price with.
        clock.Advance(TimeSpan.FromHours(73));
        await services.GetRequiredService<IPricingChangeNotifier>().FxChangedAsync(Ct);
        await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

        (await ViewCurrenciesAsync(scenario.P2Variant)).Should().BeEmpty(
            "a non-USD reference needs a usable rate to establish its storefront USD price");

        (await ViewCurrenciesAsync(scenario.P1Red)).Should().BeEquivalentTo(["USD", "AED"],
            "AED is pegged to USD, and a peg does not age");
    }

    [Fact]
    public async Task Disabled_Currency_Leaves_The_Views()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        var admin = services.GetRequiredService<IPricingAdminService>();

        Succeeded(await admin.SetCurrencyEnabledAsync("GBP", enabled: false, scenario.Super, Ct));

        try
        {
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

            (await ViewCurrenciesAsync(scenario.P1Red)).Should().NotContain("GBP",
                "a currency the seller stopped selling in must not stay on the shelf");
        }
        finally
        {
            Succeeded(await admin.SetCurrencyEnabledAsync("GBP", enabled: true, scenario.Super, Ct));
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);
        }
    }

    /// <summary>
    /// Every view row for these variants, in every currency the view holds, against the quote the
    /// cart would get for the same variant and currency.
    /// </summary>
    private async Task AssertParityAsync(IServiceProvider services, IReadOnlyList<long> variants)
    {
        var quotes = services.GetRequiredService<IPriceQuotePort>();
        var rows = await ViewRowsAsync(variants);

        rows.Should().NotBeEmpty("a parity test over no rows proves nothing");

        foreach (var currency in rows.Select(row => row.Currency).Distinct())
        {
            var quoted = (await quotes.QuoteStorefrontAsync(variants, currency, DateTimeOffset.UtcNow, Ct)).Value!;

            foreach (var row in rows.Where(row => row.Currency == currency))
            {
                quoted.Should().ContainKey(row.VariantId,
                    "the view shows {0} in {1}, so the cart must be able to price it",
                    row.VariantId, currency);

                var quote = quoted[row.VariantId];
                quote.ReferenceMinor.Should().Be(row.PriceMinor,
                    "variant {0} in {1}", row.VariantId, currency);
                quote.Source.ToString().Should().Be(row.PriceSource,
                    "variant {0} in {1}", row.VariantId, currency);
            }
        }
    }

    private async Task<List<(long VariantId, string Currency, long PriceMinor, string PriceSource)>>
        ViewRowsAsync(IReadOnlyList<long> variantIds)
    {
        await using var connection = new NpgsqlConnection(fixture.AppConnectionString);
        await connection.OpenAsync(Ct);

        await using var command = new NpgsqlCommand(
            """
            SELECT variant_id, currency, price_minor, price_source
            FROM catalog.mv_storefront_variant WHERE variant_id = ANY (@ids)
            """,
            connection);
        command.Parameters.AddWithValue("ids", variantIds.ToArray());

        var rows = new List<(long, string, long, string)>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetInt64(0), reader.GetString(1).Trim(), reader.GetInt64(2),
                reader.GetString(3)));
        }

        return rows;
    }

    private async Task<List<string>> ViewCurrenciesAsync(long variantId) =>
        [.. (await ViewRowsAsync([variantId])).Select(row => row.Currency).Order()];

    private async Task<List<long>> ViewPricesAsync(long variantId, string currency) =>
        [.. (await ViewRowsAsync([variantId]))
            .Where(row => row.Currency == currency).Select(row => row.PriceMinor)];

    private static void Succeeded(Mkbj.Outcomes.Result result) =>
        result.IsSuccess.Should().BeTrue(result.Error?.Message);

    private static void Succeeded<T>(Mkbj.Outcomes.Result<T> result) =>
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
}
