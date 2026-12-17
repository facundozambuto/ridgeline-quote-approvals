using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Extraction;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Routing;
using RidgelineQuotes.Api.Rules;
using RidgelineQuotes.Api.Stock;

namespace RidgelineQuotes.Api.Quotes;

public sealed record QuoteEvaluation(PricedQuote Pricing, ApprovalRoute Route, IReadOnlyList<ReviewFlag> Flags);

/// <summary>Runs every check on a new draft: pricing, extraction confidence, stock and routing.</summary>
public sealed class QuoteEvaluator(
    PricingService pricing, StockCheckService stock, ApprovalRouter router, ApprovalRules rules)
{
    public async Task<QuoteEvaluation> EvaluateAsync(DraftQuote draft, CancellationToken cancellationToken)
    {
        var priced = pricing.Price(draft);
        var stockCheck = await stock.CheckAsync(draft, cancellationToken);
        var route = router.Route(draft.CustomerId, priced.Totals);

        // By line, with the flags about the whole quote at the end.
        var flags = priced.Flags
            .Concat(ExtractionCheck.Check(draft, rules))
            .Concat(stockCheck.Flags)
            .Concat(route.Flags)
            .OrderBy(flag => flag.Line ?? int.MaxValue)
            .ToList();

        return new QuoteEvaluation(priced, route, flags);
    }
}
