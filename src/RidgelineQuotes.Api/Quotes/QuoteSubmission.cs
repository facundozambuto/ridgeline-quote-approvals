using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Duplicates;
using RidgelineQuotes.Api.Persistence;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Routing;

namespace RidgelineQuotes.Api.Quotes;

/// <param name="Requirement">Who must approve besides the specialist. Only for new quotes.</param>
public sealed record SubmissionResult(SubmissionKind Kind, Quote Quote, ApprovalRequirement? Requirement);

/// <summary>Takes in a draft: finds duplicates, evaluates it and puts it at the first stage of the workflow.</summary>
public sealed class QuoteSubmission(
    QuoteDatabase database, DuplicateDetector detector, QuoteEvaluator evaluator, PricingService pricing, TimeProvider clock)
{
    private const string Actor = "system";

    public async Task<SubmissionResult> SubmitAsync(DraftQuote draft, CancellationToken cancellationToken = default)
    {
        QuoteEvaluation? evaluation = null;
        if (Classify(draft) is SubmissionKind.New)
            evaluation = await evaluator.EvaluateAsync(draft, cancellationToken);

        // The stock check can take a while, so classify again under the write lock: another request may
        // have stored the same quote in the meantime.
        using var session = database.Write();
        var submission = detector.Classify(draft, session.GetReceived(draft.DraftId, draft.RfqId));

        var quote = submission.Kind switch
        {
            SubmissionKind.New => AddNew(session, draft, evaluation!),
            SubmissionKind.Duplicate => AddDuplicate(session, draft, submission),
            SubmissionKind.Retry => KeepExisting(session, draft, "draft_resubmitted", "Identical content; the existing quote was returned."),
            _ => KeepExisting(session, draft, "draft_conflict", "Known draft_id with different content; the existing quote was kept.")
        };

        session.Commit();
        return new SubmissionResult(
            submission.Kind, quote, submission.Kind == SubmissionKind.New ? evaluation!.Route.Requirement : null);
    }

    private SubmissionKind Classify(DraftQuote draft)
    {
        using var session = database.Read();
        return detector.Classify(draft, session.GetReceived(draft.DraftId, draft.RfqId)).Kind;
    }

    private Quote AddNew(QuoteSession session, DraftQuote draft, QuoteEvaluation evaluation) =>
        Add(session, "draft_received", new Quote
        {
            Draft = draft,
            Status = evaluation.Flags.Count > 0 ? QuoteStatus.NeedsSpecialistReview
                : evaluation.Route.Requirement == ApprovalRequirement.ApproverRequired ? QuoteStatus.PendingApprover
                : QuoteStatus.PendingFinalApprover,
            Lines = evaluation.Pricing.Lines,
            Totals = evaluation.Pricing.Totals,
            ApproverId = evaluation.Route.ApproverId,
            Flags = evaluation.Flags,
            DuplicateOf = null,
            UpdatedAt = clock.GetUtcNow()
        });

    /// <summary>A duplicate is priced for information only: no stock call and no approval request.</summary>
    private Quote AddDuplicate(QuoteSession session, DraftQuote draft, Submission submission)
    {
        var priced = pricing.Price(draft);
        return Add(session, "duplicate_received", new Quote
        {
            Draft = draft,
            Status = QuoteStatus.Duplicate,
            Lines = priced.Lines,
            Totals = priced.Totals,
            ApproverId = null,
            Flags = submission.Flags,
            DuplicateOf = submission.DuplicateOf,
            UpdatedAt = clock.GetUtcNow()
        });
    }

    private Quote Add(QuoteSession session, string action, Quote quote)
    {
        session.Insert(quote);
        var changes = new List<FieldChange>
        {
            new("status", null, quote.Status.Name()),
            new("net_total", null, Format(quote.Totals?.RoundedNet)),
            new("effective_discount_pct", null, Format(quote.Totals?.RoundedEffectiveDiscountPct)),
            new("approver_id", null, quote.ApproverId),
            new("duplicate_of", null, quote.DuplicateOf)
        };
        var flags = quote.Flags.Select(flag => flag.Line is null ? flag.Reason : $"line {flag.Line}: {flag.Reason}");
        Audit(session, quote.Draft, action, changes.Where(change => change.After is not null).ToList(),
            quote.Flags.Count == 0 ? null : "Flags: " + string.Join("; ", flags));
        return quote;
    }

    private Quote KeepExisting(QuoteSession session, DraftQuote draft, string action, string detail)
    {
        Audit(session, draft, action, [], detail);
        return session.Get(draft.DraftId)!;
    }

    private void Audit(QuoteSession session, DraftQuote draft, string action, IReadOnlyList<FieldChange> changes, string? detail) =>
        session.AddAudit(new AuditEntry(0, draft.DraftId, clock.GetUtcNow(), Actor, null, null, action, changes, detail, null));

    private static string? Format(decimal? value) => value?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
}
