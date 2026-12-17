using System.Globalization;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Rules;

namespace RidgelineQuotes.Api.Duplicates;

/// <param name="DuplicateOf">The original draft_id when this draft was itself a duplicate.</param>
public sealed record ReceivedDraft(DraftQuote Draft, string? DuplicateOf = null);

public enum SubmissionKind
{
    New,

    /// <summary>Same RFQ and lines as a recent draft: no second approval request.</summary>
    Duplicate,

    /// <summary>The same draft sent again: answer with the existing quote.</summary>
    Retry,

    /// <summary>A known draft_id with different content: neither ignore it nor replace the existing quote.</summary>
    Conflict
}

public sealed record Submission(SubmissionKind Kind, string? DuplicateOf, IReadOnlyList<ReviewFlag> Flags);

public sealed class DuplicateDetector(ApprovalRules rules)
{
    private readonly TimeSpan _window = TimeSpan.FromHours(rules.DuplicateWindowHours);

    /// <param name="received">Drafts processed before this one. Only those with its draft_id or rfq_id matter.</param>
    public Submission Classify(DraftQuote draft, IEnumerable<ReceivedDraft> received)
    {
        var earlier = received.ToList();

        if (earlier.Find(other => other.Draft.DraftId == draft.DraftId) is { } known)
        {
            var same = DraftContent.Fingerprint(known.Draft) == DraftContent.Fingerprint(draft);
            return new Submission(same ? SubmissionKind.Retry : SubmissionKind.Conflict, known.DuplicateOf, []);
        }

        // Drafts can arrive out of order, so the distance in time counts in both directions.
        var match = earlier
            .Where(other => other.Draft.RfqId == draft.RfqId
                && (draft.CreatedAt - other.Draft.CreatedAt).Duration() <= _window
                && DraftContent.SameLines(other.Draft, draft))
            .MinBy(other => other.Draft.CreatedAt);

        if (match is null)
            return new Submission(SubmissionKind.New, null, []);

        // Always name the draft that has the approval request, not another duplicate.
        var originalId = match.DuplicateOf ?? match.Draft.DraftId;
        var original = earlier.Find(other => other.Draft.DraftId == originalId)?.Draft ?? match.Draft;
        return new Submission(SubmissionKind.Duplicate, originalId, Differences(draft, original));
    }

    /// <summary>The policy ignores these fields, but a corrected value must not disappear unnoticed.</summary>
    private static List<ReviewFlag> Differences(DraftQuote draft, DraftQuote original)
    {
        var flags = new List<ReviewFlag>();
        if (draft.ProposedDiscountPct != original.ProposedDiscountPct)
            flags.Add(new ReviewFlag(null, string.Create(CultureInfo.InvariantCulture,
                $"duplicate proposes a {draft.ProposedDiscountPct:0.##}% discount, {original.DraftId} proposed {original.ProposedDiscountPct:0.##}%")));
        if (draft.CustomerId != original.CustomerId)
            flags.Add(new ReviewFlag(null,
                $"duplicate is for customer {draft.CustomerId}, {original.DraftId} is for {original.CustomerId}"));
        return flags;
    }
}
