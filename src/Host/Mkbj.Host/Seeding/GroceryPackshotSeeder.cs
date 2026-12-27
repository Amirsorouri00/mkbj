using Mkbj.Core.Application;
using Mkbj.Domain.Common;
using Mkbj.Modules.Catalog.Application.Products.Domain;
using Mkbj.Modules.Catalog.Application.Products.Ports.Outbound;
using Mkbj.Persistence;
using Microsoft.Extensions.Logging;

namespace Mkbj.Host.Seeding;

/// <summary>Replaces reviewed Open Food Facts photos on products already in the catalogue.</summary>
public sealed class GroceryPackshotSeeder(
    IProductRepository products,
    ICatalogMediaStore media,
    ICatalogChangeNotifier notifier,
    IUnitOfWork unitOfWork,
    IIdGenerator ids,
    IClock clock,
    ILogger<GroceryPackshotSeeder> logger) : IDataSeeder
{
    private const string SourceDomain = "openfoodfacts.org";
    private const string ImageBaseUrl = "https://images.openfoodfacts.org/images/products/";

    private static readonly Packshot[] Packshots =
    [
        new("0755763000254", "075/576/300/0254/front_en.35.400.jpg", "075/576/300/0254/1.jpg"),
        new("0084744001011", "008/474/400/1011/front_en.14.400.jpg", "008/474/400/1011/front_en.14.full.jpg"),
        new("0074401310419", "007/440/131/0419/front_en.8.400.jpg", "007/440/131/0419/front_en.8.full.jpg"),
        new("0183838000074", "018/383/800/0074/front_en.33.400.jpg", "018/383/800/0074/6.jpg"),
        new("0070200790056", "007/020/079/0056/front_en.113.400.jpg", "007/020/079/0056/front_en.113.400.jpg", "png"),
    ];

    public int Order => 1100;

    public async Task SeedAsync(CancellationToken ct = default) => await ApplyAsync(ct);

    public async Task<int> ApplyAsync(CancellationToken ct = default)
    {
        var changed = 0;
        foreach (var packshot in Packshots)
        {
            var identifier = ProductIdentifier.Normalize(ProductIdentifierType.SourceId, packshot.Barcode, SourceDomain);
            var product = await products.FindByIdentifierAsync(ProductIdentifierType.SourceId, identifier, SourceDomain, ct);
            if (product is null || product.MergedIntoProductId.HasValue)
                continue;

            var fileName = $"{packshot.Barcode}.{packshot.Extension}";
            var objectKey = FormattableString.Invariant($"products/{product.Id}/grocery-packshot-v1-{fileName}");
            var originalUrl = ImageBaseUrl + packshot.OriginalPath;
            var originals = product.Media.Where(image => image.IsUsable
                && string.Equals(image.SourceUrl, originalUrl, StringComparison.Ordinal)
                && !string.Equals(image.ObjectKey, objectKey, StringComparison.Ordinal)).ToArray();
            if (originals.Length == 0)
                continue;

            var now = clock.UtcNow;
            if (!product.Media.Any(image => string.Equals(image.ObjectKey, objectKey, StringComparison.Ordinal)))
            {
                var resourceName = $"Mkbj.Host.Seeding.GroceryPackshots.{fileName}";
                await using var embedded = typeof(GroceryPackshotSeeder).Assembly.GetManifestResourceStream(resourceName)
                    ?? throw new InvalidOperationException($"Missing grocery packshot resource '{resourceName}'.");
                await media.PutAsync(objectKey, embedded, $"image/{packshot.Extension}", ct);
                product.AddMedia(ids.Generate(), objectKey, originals.Min(image => image.SortOrder),
                    product.Title, ImageBaseUrl + packshot.SourcePath, MediaUsageRights.Allowed, now);
            }

            // Replace the exact import records. The original objects remain available for recovery.
            foreach (var original in originals)
                product.RemoveMedia(original.Id, now);

            await unitOfWork.SaveChangesAsync(ct);
            changed++;
            await notifier.DisplayChangedAsync(ct);
        }

        logger.LogInformation("Updated media for {Count} grocery products.", changed);
        return changed;
    }

    private sealed record Packshot(string Barcode, string OriginalPath, string SourcePath, string Extension = "webp");
}
