using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Rules;

namespace RidgelineQuotes.Api.Routing;

public enum ApprovalRequirement
{
    /// <summary>The quote has no totals yet, so a specialist must fix it before it can be routed.</summary>
    Undetermined,
    SpecialistOnly,
    ApproverRequired
}

/// <param name="ApproverId">Who approves after the specialist, with backups applied. Null if nobody is needed or available.</param>
public sealed record ApprovalRoute(ApprovalRequirement Requirement, string? ApproverId, IReadOnlyList<ReviewFlag> Flags);

/// <summary>Decides who must approve a quote besides the specialist.</summary>
public sealed class ApprovalRouter(ReferenceData data, ApprovalRules rules, TimeProvider clock)
{
    /// <param name="totals">Exact totals: rounding first could move a quote to another tier.</param>
    public ApprovalRoute Route(string customerId, QuoteTotals? totals)
    {
        if (totals is null)
            return new ApprovalRoute(ApprovalRequirement.Undetermined, null, []);

        var tier = rules.ApprovalTiers.FirstOrDefault(tier =>
            totals.EffectiveDiscountPct > tier.EffectiveDiscountOverPct || totals.Net >= tier.NetTotalAtLeast);
        if (tier is null)
            return new ApprovalRoute(ApprovalRequirement.SpecialistOnly, null, []);

        // A stored quote is routed again after its review, and a newer export may no longer have the customer.
        var customer = data.Customers.GetValueOrDefault(customerId);
        if (tier.MatchCustomerRegion && customer is null)
            return Unassigned($"customer {customerId} not found");

        var region = tier.MatchCustomerRegion ? customer!.Region : null;
        var candidates = data.Approvers.Values
            .Where(approver => approver.Role == tier.ApproverRole && (region is null || approver.Region == region))
            .ToList();

        // Zero or several: the export does not say who decides, so do not pick one.
        if (candidates.Count != 1)
            return Unassigned($"{candidates.Count} approvers found for role {tier.ApproverRole}"
                + (region is null ? "" : $" in region {region}") + ", expected 1");

        return FindAvailable(candidates[0]) is { } available
            ? new ApprovalRoute(ApprovalRequirement.ApproverRequired, available.ApproverId, [])
            : Unassigned($"approver {candidates[0].ApproverId} is out of office and no backup is available");
    }

    private static ApprovalRoute Unassigned(string reason) =>
        new(ApprovalRequirement.ApproverRequired, null, [new ReviewFlag(null, reason)]);

    /// <summary>Follows the backups until someone is in the office. Null if the chain ends or loops.</summary>
    private Approver? FindAvailable(Approver approver)
    {
        var today = clock.CentralToday();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        var current = approver;
        while (current is not null && visited.Add(current.ApproverId))
        {
            if (!IsOutOfOffice(current, today)) return current;
            current = current.BackupApproverId is { } backup ? data.Approvers.GetValueOrDefault(backup) : null;
        }
        return null;
    }

    /// <summary>Both dates are inclusive. A missing end means the return date is not known yet.</summary>
    private static bool IsOutOfOffice(Approver approver, DateOnly today) =>
        (approver.OutOfOfficeFrom is not null || approver.OutOfOfficeTo is not null)
        && (approver.OutOfOfficeFrom is null || approver.OutOfOfficeFrom <= today)
        && (approver.OutOfOfficeTo is null || today <= approver.OutOfOfficeTo);
}
