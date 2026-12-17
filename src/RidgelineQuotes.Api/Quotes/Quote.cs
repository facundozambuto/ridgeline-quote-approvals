using System.Text.Json;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Pricing;

namespace RidgelineQuotes.Api.Quotes;

public enum QuoteStatus
{
    NeedsSpecialistReview,
    PendingApprover,
    PendingFinalApprover,
    Approved,
    Rejected,
    Duplicate
}

public static class QuoteStatusNames
{
    private static readonly Dictionary<string, QuoteStatus> ByName =
        Enum.GetValues<QuoteStatus>().ToDictionary(status => status.Name());

    public static IEnumerable<string> All => ByName.Keys;

    /// <summary>The name used in the API and the database, such as pending_approver.</summary>
    public static string Name(this QuoteStatus status) => JsonNamingPolicy.SnakeCaseLower.ConvertName(status.ToString());

    public static bool TryParse(string name, out QuoteStatus status) => ByName.TryGetValue(name, out status);
}

/// <summary>A draft we received, with the result of evaluating it and its place in the approval workflow.</summary>
public sealed record Quote
{
    public required DraftQuote Draft { get; init; }
    public required QuoteStatus Status { get; init; }
    public required IReadOnlyList<PricedLine> Lines { get; init; }
    public required QuoteTotals? Totals { get; init; }

    /// <summary>Who approves after the specialist, with backups applied. Null when nobody else is needed.</summary>
    public required string? ApproverId { get; init; }

    public required IReadOnlyList<ReviewFlag> Flags { get; init; }
    public required string? DuplicateOf { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A decision someone made at one stage of the workflow.</summary>
public sealed record Approval(string Stage, string UserId, string Decision, string? Comment, DateTimeOffset At);

public sealed record FieldChange(string Field, string? Before, string? After);

/// <summary>One row of the audit log: who did what, when, and what it changed.</summary>
public sealed record AuditEntry(
    long Id,
    string DraftId,
    DateTimeOffset At,
    string ActorId,
    string? ActorName,
    string? ActorRole,
    string Action,
    IReadOnlyList<FieldChange> Changes,
    string? Detail,
    string? Comment);
