namespace RidgelineQuotes.Api.Pricing;

/// <param name="ExportMaxAge">An older reporting export must be confirmed by a specialist.</param>
public sealed record PricingRules(TimeSpan ExportMaxAge);
