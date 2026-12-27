using Mkbj.Modules.Pricing.Application.Fx.Domain;
using Mkbj.Modules.Pricing.Application.Fx.Services;
using Mkbj.Modules.Pricing.Application.Prices.Domain;
using Mkbj.Modules.Pricing.Application.Prices.Ports.Inbound;
using Mkbj.Modules.Pricing.Application.Prices.Ports.Outbound;
using Mkbj.Outcomes;

namespace Mkbj.Modules.Pricing.Application.Prices.Services;

public sealed class PriceQuoteService(
    IVariantPriceRepository prices,
    FxBookLoader books,
    IPricingChangeNotifier notifier) : IPriceQuotePort
{
    public Task<Result<IReadOnlyDictionary<long, PriceQuote>>> QuoteAsync(
        IReadOnlyCollection<long> variantIds, string currency, DateTimeOffset now,
        CancellationToken ct = default) =>
        QuoteAsync(variantIds, currency, now, storefront: false, ct);

    public Task<Result<IReadOnlyDictionary<long, PriceQuote>>> QuoteStorefrontAsync(
        IReadOnlyCollection<long> variantIds, string currency, DateTimeOffset now,
        CancellationToken ct = default) =>
        QuoteAsync(variantIds, currency, now, storefront: true, ct);

    private async Task<Result<IReadOnlyDictionary<long, PriceQuote>>> QuoteAsync(
        IReadOnlyCollection<long> variantIds, string currency, DateTimeOffset now,
        bool storefront, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(variantIds);

        var (book, currencies) = await books.LoadAsync(ct);

        var enabled = FxBookLoader.RequireEnabled(currencies, currency);
        if (enabled.IsFailure)
            return Result.Failure<IReadOnlyDictionary<long, PriceQuote>>(enabled.Error!);

        var quotes = new Dictionary<long, PriceQuote>(variantIds.Count);
        if (variantIds.Count == 0)
            return Result.Success<IReadOnlyDictionary<long, PriceQuote>>(quotes);

        // The book is resolved from, not re-read: quoting a page of variants asks the same few
        // pairs over and over, and each answer has to be the same one.
        Result<FxResolution> ResolveRate(string from, string to) =>
            FxRateResolver.Resolve(book, from, to, now);

        foreach (var price in await prices.GetByVariantIdsAsync(variantIds, ct))
        {
            var quote = storefront
                ? PriceResolver.ResolveStorefront(price, enabled.Value!, ResolveRate, out _)
                : PriceResolver.Resolve(price, enabled.Value!, ResolveRate, out _);

            // Unquotable variants are dropped, not reported. See IPriceQuotePort.
            if (quote is not null) quotes[price.VariantId] = quote;
        }

        return Result.Success<IReadOnlyDictionary<long, PriceQuote>>(quotes);
    }

    public Task<long> GetVersionAsync(CancellationToken ct = default) =>
        notifier.CurrentVersionAsync(ct);
}
