using System.Globalization;
using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Pricing;

/// <summary>
/// Prices a draft from the reporting export. When a price cannot be determined the quote gets a flag
/// and no totals, so a specialist decides instead of the service guessing.
/// </summary>
public sealed class PricingService(ReferenceData data, PricingRules rules, TimeProvider clock)
{
    private readonly ILookup<(string CustomerId, string PartNumber), ContractPrice> _contracts =
        data.ContractPrices.ToLookup(contract => (contract.CustomerId, contract.PartNumber));

    public PricedQuote Price(DraftQuote draft)
    {
        var flags = new List<ReviewFlag>();
        var lines = new List<PricedLine>();
        var today = clock.CentralToday();

        if (ExportAgeCheck.Check(data.ExportedAt, clock.GetUtcNow(), rules.ExportMaxAge) is { } staleExport)
            flags.Add(staleExport);

        var customerKnown = data.Customers.ContainsKey(draft.CustomerId);
        if (!customerKnown)
            flags.Add(new ReviewFlag(null, $"customer {draft.CustomerId} not found"));

        var discountValid = draft.ProposedDiscountPct is >= 0 and <= 100;
        if (!discountValid)
            flags.Add(new ReviewFlag(null, Text($"proposed discount {draft.ProposedDiscountPct}% is not between 0 and 100")));

        foreach (var line in draft.Lines)
        {
            if (PriceLine(draft.CustomerId, line, today, flags) is { } priced)
                lines.Add(priced);
        }

        // Without the customer we cannot know whether a contract price applies.
        var complete = customerKnown && discountValid && lines.Count == draft.Lines.Count;
        return new PricedQuote(lines, complete ? Total(draft, lines, flags) : null, flags);
    }

    private PricedLine? PriceLine(string customerId, DraftLine line, DateOnly today, List<ReviewFlag> flags)
    {
        if (!data.Products.TryGetValue(line.PartNumber, out var product))
        {
            Flag($"part {line.PartNumber} not found in the product list");
            return null;
        }

        if (!string.Equals(product.Status, "active", StringComparison.OrdinalIgnoreCase))
            Flag($"part {line.PartNumber} is {product.Status}"
                + (product.ReplacedBy is null ? "" : $", replaced by {product.ReplacedBy}"));

        if (line.Quantity <= 0)
        {
            Flag(Text($"quantity {line.Quantity} is not valid"));
            return null;
        }

        // The price is per product unit, so a box priced as a single piece would be badly wrong.
        if (!string.Equals(product.Unit, line.Unit, StringComparison.OrdinalIgnoreCase))
        {
            Flag($"unit {line.Unit} does not match the product unit {product.Unit}");
            return null;
        }

        var contracts = _contracts[(customerId, line.PartNumber)].ToList();
        var valid = contracts.Where(contract => contract.ValidFrom <= today && today <= contract.ValidTo).ToList();

        if (valid.Select(contract => contract.Price).Distinct().Count() > 1)
        {
            Flag("more than one contract price is valid today");
            return null;
        }

        if (valid.Count > 0)
            return new PricedLine(line.Line, line.PartNumber, line.Quantity, product.ListPrice, valid[0].Price, PriceSource.Contract);

        var expired = contracts.Where(contract => contract.ValidTo < today).ToList();
        if (expired.Count > 0)
            Flag(Text($"contract price expired on {expired.Max(contract => contract.ValidTo):yyyy-MM-dd}, list price used"));

        return new PricedLine(line.Line, line.PartNumber, line.Quantity, product.ListPrice, product.ListPrice, PriceSource.List);

        void Flag(string reason) => flags.Add(new ReviewFlag(line.Line, reason));
    }

    private static QuoteTotals? Total(DraftQuote draft, List<PricedLine> lines, List<ReviewFlag> flags)
    {
        var listTotal = lines.Sum(line => line.ListPrice * line.Quantity);
        if (listTotal == 0)
        {
            flags.Add(new ReviewFlag(null, "quote total at list price is zero"));
            return null;
        }

        var beforeDiscount = lines.Sum(line => line.UnitPrice * line.Quantity);
        return new QuoteTotals(beforeDiscount * (1 - draft.ProposedDiscountPct / 100), listTotal);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
