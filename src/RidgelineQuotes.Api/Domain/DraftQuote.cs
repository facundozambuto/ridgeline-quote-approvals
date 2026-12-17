namespace RidgelineQuotes.Api.Domain;

public sealed record DraftQuote
{
    public required string DraftId { get; init; }
    public required string RfqId { get; init; }
    public required string CustomerId { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required string PreparedBy { get; init; }
    public required decimal ProposedDiscountPct { get; init; }
    public required IReadOnlyList<DraftLine> Lines { get; init; }
    public string? Note { get; init; }
}

public sealed record DraftLine
{
    public required int Line { get; init; }
    public required string PartNumber { get; init; }
    public required string Description { get; init; }
    public required int Quantity { get; init; }
    public required string Unit { get; init; }
    public required decimal ExtractionConfidence { get; init; }
}
