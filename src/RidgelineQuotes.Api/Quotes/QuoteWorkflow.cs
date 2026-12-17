using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Persistence;
using RidgelineQuotes.Api.Routing;
using RidgelineQuotes.Api.Rules;

namespace RidgelineQuotes.Api.Quotes;

public enum Decision { Approve, Reject }

public enum DecisionOutcome { Done, QuoteNotFound, Forbidden, NotPossible }

public sealed record DecisionResult(DecisionOutcome Outcome, Quote? Quote, string? Problem);

/// <summary>
/// needs_specialist_review (if flagged) -> pending_approver (if required) -> pending_final_approver -> approved.
/// Whoever can approve a stage can also reject it. Refused attempts are audited too.
/// </summary>
public sealed class QuoteWorkflow(
    QuoteDatabase database, ReferenceData data, ApprovalRules rules, ApprovalRouter router, TimeProvider clock)
{
    public DecisionResult Decide(string draftId, string userId, Decision decision, string? comment)
    {
        // The write lock is held from reading the status to saving the new one, so two decisions cannot overlap.
        using var session = database.Write();

        if (session.Get(draftId) is not { } quote)
            return new DecisionResult(DecisionOutcome.QuoteNotFound, null, $"Quote {draftId} does not exist.");

        var user = data.Approvers.GetValueOrDefault(userId);

        if (quote.Status is QuoteStatus.Approved or QuoteStatus.Rejected or QuoteStatus.Duplicate)
            return Refuse(DecisionOutcome.NotPossible, $"The quote is already {quote.Status.Name()}.");

        if (WhyNotAllowed(quote, user) is { } reason)
            return Refuse(DecisionOutcome.Forbidden, reason);

        var next = quote with { Status = QuoteStatus.Rejected, UpdatedAt = clock.GetUtcNow() };
        if (decision == Decision.Approve)
        {
            var (advanced, problem) = Advance(next with { Status = quote.Status });
            if (advanced is null) return Refuse(DecisionOutcome.NotPossible, problem!);
            next = advanced;
        }

        session.UpdateProgress(next);
        session.AddApproval(draftId, new Approval(
            quote.Status.Name(), userId, decision == Decision.Approve ? "approved" : "rejected", comment, next.UpdatedAt));

        var changes = new List<FieldChange> { new("status", quote.Status.Name(), next.Status.Name()) };
        if (quote.ApproverId != next.ApproverId)
            changes.Add(new FieldChange("approver_id", quote.ApproverId, next.ApproverId));
        Audit(decision == Decision.Approve ? "approve" : "reject", changes, null);

        session.Commit();
        return new DecisionResult(DecisionOutcome.Done, next, null);

        DecisionResult Refuse(DecisionOutcome outcome, string problem)
        {
            Audit(decision == Decision.Approve ? "approve_refused" : "reject_refused", [], problem);
            session.Commit();
            return new DecisionResult(outcome, quote, problem);
        }

        void Audit(string action, IReadOnlyList<FieldChange> changes, string? detail) => session.AddAudit(new AuditEntry(
            0, draftId, clock.GetUtcNow(), userId, user?.Name, user?.Role, action, changes, detail, comment));
    }

    private string? WhyNotAllowed(Quote quote, Approver? user)
    {
        if (user is null) return "Unknown user.";

        if (quote.Status == QuoteStatus.PendingApprover)
        {
            // By id, not by role: a backup can have a different role from the person they replace.
            return user.ApproverId == quote.ApproverId ? null : $"Only {quote.ApproverId} can decide at this stage.";
        }

        if (user.Role != rules.SpecialistRole)
            return "Only a quote specialist can decide at this stage.";

        return quote.Status == QuoteStatus.PendingFinalApprover && IsPreparer(quote, user)
            ? "The final decision must come from a different specialist than the one who prepared the quote."
            : null;
    }

    private static bool IsPreparer(Quote quote, Approver user) =>
        string.Equals(quote.Draft.PreparedBy.Trim(), user.ApproverId, StringComparison.OrdinalIgnoreCase);

    private (Quote? Quote, string? Problem) Advance(Quote quote)
    {
        if (quote.Status == QuoteStatus.PendingFinalApprover)
            return (quote with { Status = QuoteStatus.Approved }, null);

        if (quote.Status == QuoteStatus.PendingApprover)
            return (quote with { Status = QuoteStatus.PendingFinalApprover }, null);

        // Route again: the review may take days, and who is out of office changes in the meantime.
        var route = router.Route(quote.Draft.CustomerId, quote.Totals);
        return route switch
        {
            { Requirement: ApprovalRequirement.Undetermined } =>
                (null, "The quote could not be priced, so it can only be rejected."),
            { Requirement: ApprovalRequirement.SpecialistOnly } =>
                (quote with { Status = QuoteStatus.PendingFinalApprover, ApproverId = null }, null),
            { ApproverId: null } =>
                (null, $"The quote cannot be routed: {route.Flags[0].Reason}."),
            _ => (quote with { Status = QuoteStatus.PendingApprover, ApproverId = route.ApproverId }, null)
        };
    }
}
