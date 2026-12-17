using Microsoft.AspNetCore.Mvc;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Duplicates;
using RidgelineQuotes.Api.Persistence;
using RidgelineQuotes.Api.Quotes;

namespace RidgelineQuotes.Api.Endpoints;

public sealed record DecisionRequest(string? Comment);

/// <summary>A quote as shown by the API, with rounded amounts.</summary>
public sealed record QuoteView(
    string DraftId,
    string RfqId,
    string CustomerId,
    string Status,
    string PreparedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    decimal ProposedDiscountPct,
    decimal? TotalAtList,
    decimal? NetTotal,
    decimal? EffectiveDiscountPct,
    string? ApproverId,
    string? DuplicateOf,
    IReadOnlyList<ReviewFlag> SpecialistReviewFlags,
    IReadOnlyList<QuoteLineView> Lines,
    IReadOnlyList<Approval> Approvals)
{
    public static QuoteView From(Quote quote, IReadOnlyList<Approval> approvals) => new(
        quote.Draft.DraftId,
        quote.Draft.RfqId,
        quote.Draft.CustomerId,
        quote.Status.Name(),
        quote.Draft.PreparedBy,
        quote.Draft.CreatedAt,
        quote.UpdatedAt,
        quote.Draft.ProposedDiscountPct,
        quote.Totals?.RoundedList,
        quote.Totals?.RoundedNet,
        quote.Totals?.RoundedEffectiveDiscountPct,
        quote.ApproverId,
        quote.DuplicateOf,
        quote.Flags,
        quote.Draft.Lines.Select(line =>
        {
            var priced = quote.Lines.FirstOrDefault(priced => priced.Line == line.Line);
            return new QuoteLineView(line.Line, line.PartNumber, line.Description, line.Quantity, line.Unit,
                priced?.ListPrice, priced?.UnitPrice, priced?.Source.ToString().ToLowerInvariant());
        }).ToList(),
        approvals);
}

/// <param name="UnitPrice">Before the proposed discount. Null when the line could not be priced.</param>
public sealed record QuoteLineView(
    int Line, string PartNumber, string Description, int Quantity, string Unit,
    decimal? ListPrice, decimal? UnitPrice, string? PriceSource);

public static class QuoteEndpoints
{
    public static void MapQuoteEndpoints(this IEndpointRouteBuilder app)
    {
        var quotes = app.MapGroup("/quotes");
        quotes.MapPost("/", Submit);
        quotes.MapGet("/", List);
        quotes.MapGet("/{draftId}", Get);
        quotes.MapGet("/{draftId}/audit", GetAudit);
        quotes.MapPost("/{draftId}/approve", (string draftId, [FromHeader(Name = "X-User-Id")] string? userId,
            DecisionRequest? request, QuoteWorkflow workflow, QuoteDatabase database) =>
            Decide(draftId, userId, Decision.Approve, request, workflow, database));
        quotes.MapPost("/{draftId}/reject", (string draftId, [FromHeader(Name = "X-User-Id")] string? userId,
            DecisionRequest? request, QuoteWorkflow workflow, QuoteDatabase database) =>
            Decide(draftId, userId, Decision.Reject, request, workflow, database));
    }

    private static async Task<IResult> Submit(
        DraftQuote draft, QuoteSubmission submission, QuoteDatabase database, CancellationToken cancellationToken)
    {
        if (FindProblem(draft) is { } problem)
            return Problem(StatusCodes.Status400BadRequest, problem);

        var result = await submission.SubmitAsync(draft, cancellationToken);
        return result.Kind switch
        {
            SubmissionKind.Conflict => Problem(StatusCodes.Status409Conflict,
                $"Draft {draft.DraftId} already exists with different content."),
            SubmissionKind.Retry => Results.Ok(View(database, result.Quote)),
            _ => Results.Created($"/quotes/{Uri.EscapeDataString(draft.DraftId)}", View(database, result.Quote))
        };
    }

    private static IResult List(string? status, QuoteDatabase database)
    {
        QuoteStatus? filter = null;
        if (!string.IsNullOrEmpty(status))
        {
            if (!QuoteStatusNames.TryParse(status, out var parsed))
                return Problem(StatusCodes.Status400BadRequest,
                    $"Unknown status. Use one of: {string.Join(", ", QuoteStatusNames.All)}.");
            filter = parsed;
        }

        using var session = database.Read();
        return Results.Ok(session.List(filter)
            .Select(quote => QuoteView.From(quote, session.GetApprovals(quote.Draft.DraftId)))
            .ToList());
    }

    private static IResult Get(string draftId, QuoteDatabase database)
    {
        using var session = database.Read();
        return session.Get(draftId) is { } quote
            ? Results.Ok(QuoteView.From(quote, session.GetApprovals(draftId)))
            : NotFound(draftId);
    }

    private static IResult GetAudit(string draftId, QuoteDatabase database)
    {
        using var session = database.Read();
        return session.Get(draftId) is null ? NotFound(draftId) : Results.Ok(session.GetAudit(draftId));
    }

    private static IResult Decide(string draftId, string? userId, Decision decision, DecisionRequest? request,
        QuoteWorkflow workflow, QuoteDatabase database)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return Problem(StatusCodes.Status401Unauthorized, "The X-User-Id header is required.");

        var result = workflow.Decide(draftId, userId.Trim(), decision, request?.Comment);
        return result.Outcome switch
        {
            DecisionOutcome.Done => Results.Ok(View(database, result.Quote!)),
            DecisionOutcome.QuoteNotFound => NotFound(draftId),
            DecisionOutcome.Forbidden => Problem(StatusCodes.Status403Forbidden, result.Problem!),
            _ => Problem(StatusCodes.Status409Conflict, result.Problem!)
        };
    }

    private static QuoteView View(QuoteDatabase database, Quote quote)
    {
        using var session = database.Read();
        return QuoteView.From(quote, session.GetApprovals(quote.Draft.DraftId));
    }

    /// <summary>Finds what JSON parsing lets through, such as explicit nulls. Business problems become flags instead.</summary>
    private static string? FindProblem(DraftQuote draft)
    {
        if (string.IsNullOrWhiteSpace(draft.DraftId)) return "draft_id is required.";
        if (string.IsNullOrWhiteSpace(draft.RfqId)) return "rfq_id is required.";
        if (string.IsNullOrWhiteSpace(draft.CustomerId)) return "customer_id is required.";
        if (string.IsNullOrWhiteSpace(draft.PreparedBy)) return "prepared_by is required.";
        if (draft.Lines is not { Count: > 0 }) return "At least one line is required.";
        if (draft.Lines.Any(line => line is null || line.Description is null
            || string.IsNullOrWhiteSpace(line.PartNumber) || string.IsNullOrWhiteSpace(line.Unit)))
            return "Every line needs part_number, description and unit.";
        return draft.Lines.DistinctBy(line => line.Line).Count() < draft.Lines.Count ? "Line numbers must be unique." : null;
    }

    private static IResult NotFound(string draftId) =>
        Problem(StatusCodes.Status404NotFound, $"Quote {draftId} does not exist.");

    private static IResult Problem(int status, string detail) => Results.Problem(detail, statusCode: status);
}
