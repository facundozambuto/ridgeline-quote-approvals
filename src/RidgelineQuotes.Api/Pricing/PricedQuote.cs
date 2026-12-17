using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Pricing;

public enum PriceSource { List, Contract }

/// <param name="UnitPrice">Contract or list price, before the proposed discount.</param>
public sealed record PricedLine(int Line, string PartNumber, int Quantity, decimal ListPrice, decimal UnitPrice, PriceSource Source);

/// <summary>Exact amounts. Approval tiers must use these, not the rounded values.</summary>
public sealed record QuoteTotals(decimal Net, decimal List)
{
    public decimal EffectiveDiscountPct => (1 - Net / List) * 100;

    public decimal RoundedList => Round(List);
    public decimal RoundedNet => Round(Net);
    public decimal RoundedEffectiveDiscountPct => Round(EffectiveDiscountPct);

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <param name="Lines">The lines that could be priced.</param>
/// <param name="Totals">Null when any part of the quote could not be priced; a flag says why.</param>
public sealed record PricedQuote(
    IReadOnlyList<PricedLine> Lines,
    QuoteTotals? Totals,
    IReadOnlyList<ReviewFlag> Flags);
