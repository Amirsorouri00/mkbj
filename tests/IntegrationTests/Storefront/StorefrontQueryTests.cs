using AwesomeAssertions;
using Mkbj.IntegrationTests.Support;
using Mkbj.Modules.Catalog.Adapter.Outbound.Storefront;
using Mkbj.Modules.Catalog.Application.Products.Domain;
using Mkbj.Modules.Catalog.Application.Products.Ports.Inbound;
using Mkbj.Modules.Catalog.QueryApplication.Products;
using Mkbj.Modules.Catalog.QueryApplication.Storefront;
using Mkbj.Modules.Pricing.Application.Prices.Ports.Inbound;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Mkbj.IntegrationTests.Storefront;

/// <summary>
/// The browse API's read side, over the materialized views.
/// </summary>
[Collection(PostgresSuite.Name)]
public sealed class StorefrontQueryTests(PostgresFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Home_Has_New_Arrivals_Newest_First_And_Unsold_Products_Are_Not_Best_Sellers()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);
        var home = Value(await Queries(scope).GetHomeAsync("USD", Ct));

        home.Currency.Should().Be("USD");

        // Phase 3 asserted this section was empty, because popularity was a literal zero. It is
        // a real column now, and the suite shares a database, so what this scenario can claim is
        // only that its own unsold products are absent from it.
        home.BestSellers.Select(card => card.ProductId).Should().NotContain(
            [scenario.P1, scenario.P2], "a product with no sales is not a best seller");

        var ours = home.NewArrivals.Select(card => card.ProductId).ToList();
        ours.Should().Contain([scenario.P1, scenario.P2]);
        ours.Should().NotContain(scenario.P3, "a Draft product is not an arrival");

        // Newest first: this scenario's products are the most recent in the shop, and P2 was
        // created after P1.
        ours.IndexOf(scenario.P2).Should().BeLessThan(ours.IndexOf(scenario.P1));
    }

    [Fact]
    public async Task Home_Featured_Categories_Are_At_Most_Eight_With_Products()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);
        var home = Value(await Queries(scope).GetHomeAsync("USD", Ct));

        home.FeaturedCategories.Should().HaveCountLessThanOrEqualTo(8);
        home.FeaturedCategories.Should().OnlyContain(tile => tile.ProductCount > 0,
            "a tile nobody can click through to anything is worse than no tile");

        home.FeaturedCategories.Select(tile => tile.CategoryId).Should().OnlyHaveUniqueItems();
        home.CategorySections.Should().HaveCountLessThanOrEqualTo(3);
        home.CategorySections.Should().OnlyContain(section => section.Products.Count > 0 && section.Products.Count <= 10,
            "a configured home department line must be useful without becoming an unbounded product dump");
        home.CategorySections.Select(section => section.CategoryId).Should().OnlyHaveUniqueItems();

        // Not asserted: that this scenario's root is among them. The suite shares a database and
        // the section keeps the eight largest, so that would be a claim about every other test's
        // data rather than about the section.
        _ = scenario;
    }

    [Fact]
    public async Task Pdp_Returns_Variants_Prices_Media_And_Breadcrumb()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);
        var home = Value(await Queries(scope).GetHomeAsync("USD", Ct));
        var slug = home.NewArrivals.Single(card => card.ProductId == scenario.P1).Slug;

        var product = Value(await Queries(scope).GetProductBySlugAsync(slug, "USD", Ct));

        product.ProductId.Should().Be(scenario.P1);
        product.Variants.Select(offer => offer.Price.Amount).Should().Equal("20.00", "25.00");
        product.Variants.Should().OnlyContain(offer => offer.Price.Currency == "USD");

        product.AttributeOptions.Should().ContainKey("colour")
            .WhoseValue.Should().Equal("Blue", "Red");

        product.Breadcrumb.Select(crumb => crumb.CategoryId)
            .Should().BeEquivalentTo([scenario.RootCategoryId, scenario.ChildCategoryId],
                config => config.WithStrictOrdering(), "a breadcrumb reads root to leaf");

        product.ImageUrls.Should().NotBeEmpty();
        var mediaBaseUrl = scope.ServiceProvider.GetRequiredService<IOptions<StorefrontOptions>>()
            .Value.MediaBaseUrl.TrimEnd('/');
        product.ImageUrls.Should().OnlyContain(
            url => url.StartsWith($"{mediaBaseUrl}/products/", StringComparison.Ordinal),
            "storefront media must use the configured browser-facing object-storage base URL");
    }

    [Fact]
    public async Task Pdp_Of_Draft_Is_Not_Found()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        // The slug exists in catalog.products; the product is not in the storefront. A visitor
        // must not be able to tell a Draft product from a misspelled slug.
        var slug = await SlugOfAsync(scope, scenario.P3);
        var result = await Queries(scope).GetProductBySlugAsync(slug, "USD", Ct);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("NOT_FOUND");
        result.Error.HttpStatus.Should().Be(404);
    }

    [Theory]
    [InlineData("ZZZ")]
    [InlineData("")]
    public async Task Unknown_Or_Disabled_Currency_Is_Currency_Not_Enabled(string currency)
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var home = await Queries(scope).GetHomeAsync(currency, Ct);

        home.IsFailure.Should().BeTrue();
        home.Error!.Code.Should().Be("CURRENCY_NOT_ENABLED");
        home.Error.HttpStatus.Should().Be(422,
            "the request is well formed and the shop simply does not sell in it");
    }


    [Fact]
    public async Task Plp_Category_Includes_Descendants_And_Excludes_Draft_And_Deactivated()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        // The products live in the child category, and the filter names the root: containment,
        // not equality, is what a category page means.
        var page = Value(await Queries(scope).GetProductsAsync(
            Query(scenario.RootCategoryId), Ct));

        page.Items.Select(card => card.ProductId)
            .Should().BeEquivalentTo([scenario.P1, scenario.P2]);
        page.UsedTypoFallback.Should().BeFalse();
    }

    [Fact]
    public async Task Reviewed_Grocery_Exclusion_Only_Hides_The_Matching_Source_From_The_Storefront()
    {
        using var factory = await fixture.CreateFreshDatabaseFactoryAsync();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        var catalog = services.GetRequiredService<ICatalogAdminService>();
        const string reviewedBarcode = "0049000040869";

        Succeeded(await catalog.AddIdentifierAsync(scenario.P1,
            new IdentifierInput(ProductIdentifierType.SourceId, reviewedBarcode, "openfoodfacts.org"),
            scenario.Staff, Ct));
        Succeeded(await catalog.AddIdentifierAsync(scenario.P2,
            new IdentifierInput(ProductIdentifierType.SourceId, reviewedBarcode, "supplier.example"),
            scenario.Staff, Ct));
        await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

        var page = Value(await Queries(scope).GetProductsAsync(Query(scenario.RootCategoryId), Ct));
        page.Items.Should().ContainSingle().Which.ProductId.Should().Be(scenario.P2);

        var slug = await SlugOfAsync(scope, scenario.P1);
        var hidden = await Queries(scope).GetProductBySlugAsync(slug, "USD", Ct);
        hidden.IsFailure.Should().BeTrue();
        hidden.Error!.Code.Should().Be("NOT_FOUND");

        var admin = services.GetRequiredService<ICatalogAdminQueries>();
        Value(await admin.GetProductAsync(scenario.P1, Ct)).Status.Should().Be(nameof(ProductStatus.Active));
        var sellable = services.GetRequiredService<ISellableVariantPort>();
        (await sellable.GetSellableAsync([scenario.P1Red, scenario.P1Blue], Ct))
            .Select(variant => variant.VariantId).Should().BeEquivalentTo([scenario.P1Red, scenario.P1Blue]);
    }

    [Fact]
    public async Task Plp_Brand_Filter()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        var page = Value(await Queries(scope).GetProductsAsync(
            Query(scenario.RootCategoryId) with { BrandIds = [scenario.BrandBId] }, Ct));

        page.Items.Select(card => card.ProductId).Should().BeEquivalentTo([scenario.P2]);
    }

    [Fact]
    public async Task Plp_Attribute_Filter_Matches_Same_Variant()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        var page = Value(await Queries(scope).GetProductsAsync(
            Query(scenario.RootCategoryId) with
            {
                Attributes = new Dictionary<string, IReadOnlyList<string>> { ["colour"] = ["Blue"] },
            },
            Ct));

        var card = page.Items.Should().ContainSingle().Which;
        card.ProductId.Should().Be(scenario.P1);
        card.MinPrice.Amount.Should().Be("25.00",
            "the price shown is the matched variant's, not the product's cheapest");
    }

    [Fact]
    public async Task Plp_Price_Range_Is_In_Requested_Currency()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        // P2 is 30.00 EUR, which is 32.44 USD at 1.0812. P1's variants are 20.00 and 25.00 USD,
        // so a floor of 26.00 USD leaves only the converted one — the bound is applied to what
        // the visitor was shown, never to a base-currency amount nobody saw.
        var page = Value(await Queries(scope).GetProductsAsync(
            Query(scenario.RootCategoryId) with { PriceMinMinor = 2600 }, Ct));

        var card = page.Items.Should().ContainSingle().Which;
        card.ProductId.Should().Be(scenario.P2);
        card.MinPrice.Amount.Should().Be("32.44");
    }

    [Fact]
    public async Task Plp_Cursor_Pages_Without_Gaps_Or_Duplicates()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);
        var query = Query(scenario.RootCategoryId) with { Sort = StorefrontSort.PriceAsc, Limit = 1 };

        var first = Value(await Queries(scope).GetProductsAsync(query, Ct));
        first.Items.Single().ProductId.Should().Be(scenario.P1, "20.00 is the lowest");
        first.NextCursor.Should().NotBeNull();

        var second = Value(await Queries(scope).GetProductsAsync(
            query with { Cursor = first.NextCursor }, Ct));

        second.Items.Single().ProductId.Should().Be(scenario.P2);
        second.NextCursor.Should().BeNull("there is no third product to page to");
    }

    [Fact]
    public async Task A_Cursor_From_Another_Sort_Is_Refused()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);
        var query = Query(scenario.RootCategoryId) with { Sort = StorefrontSort.PriceAsc, Limit = 1 };

        var first = Value(await Queries(scope).GetProductsAsync(query, Ct));

        // Replaying it under another ordering would page from a key that means nothing there,
        // silently skipping or repeating products.
        var replayed = await Queries(scope).GetProductsAsync(
            query with { Sort = StorefrontSort.Newest, Cursor = first.NextCursor }, Ct);

        replayed.IsFailure.Should().BeTrue();
        replayed.Error!.Code.Should().Be("VALIDATION_FAILED");
    }

    [Fact]
    public async Task Search_Supports_Websearch_Syntax()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        var page = Value(await Queries(scope).GetProductsAsync(
            Query(scenario.RootCategoryId) with { Q = "kettle -glass" }, Ct));

        page.Items.Select(card => card.ProductId).Should().BeEquivalentTo([scenario.P1],
            "the minus is an exclusion, not a literal");
        page.UsedTypoFallback.Should().BeFalse();
    }

    [Fact]
    public async Task Search_Typo_Falls_Back_To_Trigram()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        var page = Value(await Queries(scope).GetProductsAsync(
            Query(scenario.RootCategoryId) with { Q = "stell kettel" }, Ct));

        page.UsedTypoFallback.Should().BeTrue(
            "full text finds nothing for a misspelling, and an empty page is a worse answer "
            + "than a near one the visitor is told about");
        page.Items.Select(card => card.ProductId).Should().Contain(scenario.P1);
    }

    [Fact]
    public async Task Facets_Count_Distinct_Products()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var scenario = await StorefrontScenario.CreateAsync(scope.ServiceProvider, Ct);

        var facets = Value(await Queries(scope).GetFacetsAsync(scenario.RootCategoryId, "USD", Ct));

        var colour = facets.Attributes.Should().ContainSingle(group => group.Key == "colour").Which;
        colour.Values.Should().BeEquivalentTo(
        [
            new FacetValueDto("Red", "Red", 1),
            new FacetValueDto("Blue", "Blue", 1),
        ]);

        facets.Brands.Should().HaveCount(2);
        facets.Brands.Should().OnlyContain(brand => brand.Count == 1);
        facets.Brands.Should().OnlyContain(brand => brand.Label.StartsWith("Steelworks")
            || brand.Label.StartsWith("Glassworks"),
            "a filter sends the id back and a visitor reads the name, so both must be carried");
        facets.Brands.Select(brand => brand.Value)
            .Should().BeEquivalentTo([
                scenario.BrandAId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                scenario.BrandBId.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

        facets.PriceBuckets.Sum(bucket => bucket.Count).Should().BeGreaterThanOrEqualTo(2);
        facets.PriceBuckets.Should().BeInAscendingOrder(bucket => bucket.From.Amount);
        facets.PriceBuckets[^1].To.Should().BeNull("the top bucket is open-ended");
    }

    [Fact]
    public async Task Relevance_Without_Q_Is_Validation_Failed()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var result = await Queries(scope).GetProductsAsync(
            Query(null) with { Sort = StorefrontSort.Relevance }, Ct);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("VALIDATION_FAILED");
        result.Error.HttpStatus.Should().Be(400);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(49)]
    public async Task An_Out_Of_Range_Limit_Is_Validation_Failed(int limit)
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();

        var result = await Queries(scope).GetProductsAsync(Query(null) with { Limit = limit }, Ct);

        result.IsFailure.Should().BeTrue();
        result.Error!.Code.Should().Be("VALIDATION_FAILED");
    }

    private static ProductListQuery Query(long? categoryId) =>
        new("USD", categoryId, null, null, null, null, null, null, null, null);

    /// <summary>
    /// A rate can expire between two refreshes, and the row stays in the view until the next one.
    /// The query carries its own <c>fx_valid_until</c> guard for exactly that window.
    /// </summary>
    /// <remarks>
    /// The wait is real seconds because <c>now()</c> is the database's clock, which no test clock
    /// moves. Two seconds is the smallest window that is not a race.
    /// </remarks>
    [Fact]
    public async Task A_Rate_That_Expired_Since_The_Refresh_Is_Not_Offered()
    {
        using var factory = fixture.CreateFactory();
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;

        var scenario = await StorefrontScenario.CreateAsync(services, Ct);
        var admin = services.GetRequiredService<IPricingAdminService>();
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(2);

        // P2 is priced in EUR, so its USD row is a conversion and carries the rate's expiry.
        Succeeded(await admin.SetFxOverrideAsync("EUR", "USD", 1.1m, expiresAt, scenario.Super, Ct));

        try
        {
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);

            var slug = await SlugOfAsync(scope, scenario.P2);
            Value(await Queries(scope).GetProductBySlugAsync(slug, "USD", Ct))
                .Variants.Should().NotBeEmpty("the override is still valid");

            await Task.Delay(expiresAt - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(500), Ct);

            Value(await Queries(scope).GetProductBySlugAsync(slug, "USD", Ct))
                .Variants.Should().BeEmpty(
                    "the view still holds the row, and the query must not offer it");
        }
        finally
        {
            Succeeded(await admin.ClearFxOverrideAsync("EUR", "USD", scenario.Super, Ct));
            await services.GetRequiredService<IStorefrontViewRefresher>().RefreshAllAsync(Ct);
        }
    }

    private static void Succeeded(Mkbj.Outcomes.Result result) =>
        result.IsSuccess.Should().BeTrue(result.Error?.Message);

    private static void Succeeded<T>(Mkbj.Outcomes.Result<T> result) =>
        result.IsSuccess.Should().BeTrue(result.Error?.Message);

    private static IStorefrontQueries Queries(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IStorefrontQueries>();

    private static async Task<string> SlugOfAsync(IServiceScope scope, long productId)
    {
        var db = scope.ServiceProvider.GetRequiredService<Mkbj.Database.MkbjDbContext>();
        var product = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
            .FirstAsync(db.Products.Where(candidate => candidate.Id == productId), Ct);

        return product.Slug;
    }

    private static T Value<T>(Mkbj.Outcomes.Result<T> result)
    {
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value!;
    }
}
