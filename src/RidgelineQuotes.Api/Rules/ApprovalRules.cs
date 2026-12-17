using System.Text.Json;
using System.Text.Json.Serialization;

namespace RidgelineQuotes.Api.Rules;

/// <summary>The approval policy, read from rules/approval_rules.json.</summary>
public sealed record ApprovalRules
{
    public required double ExportMaxAgeHours { get; init; }
    public required double StockMaxAgeHours { get; init; }
    public required double DuplicateWindowHours { get; init; }
    public required decimal MinExtractionConfidence { get; init; }

    /// <summary>Role that reviews flagged quotes and gives the final approval on every quote.</summary>
    public required string SpecialistRole { get; init; }

    /// <summary>Sorted by seniority, highest first: the first match decides. No match means specialist only.</summary>
    public required IReadOnlyList<ApprovalTier> ApprovalTiers { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow // A misspelled rule must not be ignored.
    };

    public static ApprovalRules Load(string path) => Parse(File.ReadAllText(path));

    public static ApprovalRules Parse(string json)
    {
        ApprovalRules? rules;
        try
        {
            rules = JsonSerializer.Deserialize<ApprovalRules>(json, Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The approval rules are not valid: {exception.Message}", exception);
        }

        Require(rules is not null, "the file is empty");
        Require(rules!.ExportMaxAgeHours > 0, "export_max_age_hours must be positive");
        Require(rules.StockMaxAgeHours > 0, "stock_max_age_hours must be positive");
        Require(rules.DuplicateWindowHours > 0, "duplicate_window_hours must be positive");
        Require(rules.MinExtractionConfidence is >= 0 and <= 1, "min_extraction_confidence must be between 0 and 1");
        Require(!string.IsNullOrWhiteSpace(rules.SpecialistRole), "specialist_role is required");
        Require(rules.ApprovalTiers is { Count: > 0 }, "approval_tiers must not be empty");
        foreach (var tier in rules.ApprovalTiers)
        {
            Require(!string.IsNullOrWhiteSpace(tier?.ApproverRole), "every tier needs an approver_role");
            Require(tier!.EffectiveDiscountOverPct is not null || tier.NetTotalAtLeast is not null,
                $"tier {tier.ApproverRole} needs effective_discount_over_pct or net_total_at_least");
            Require(tier.EffectiveDiscountOverPct is null or (>= 0 and < 100),
                $"tier {tier.ApproverRole}: effective_discount_over_pct must be at least 0 and below 100");
            Require(tier.NetTotalAtLeast is null or > 0,
                $"tier {tier.ApproverRole}: net_total_at_least must be positive");
        }
        Require(rules.ApprovalTiers.DistinctBy(tier => tier.Seniority).Count() == rules.ApprovalTiers.Count,
            "two tiers have the same seniority");

        var sorted = rules.ApprovalTiers.OrderByDescending(tier => tier.Seniority).ToList();
        RequireReachableTiers(sorted);
        return rules with { ApprovalTiers = sorted };
    }

    /// <summary>
    /// A senior tier with a limit at or below a junior one would take the junior tier's quotes, which means
    /// the limits or the seniorities are mixed up.
    /// </summary>
    private static void RequireReachableTiers(IReadOnlyList<ApprovalTier> tiers)
    {
        for (var junior = 1; junior < tiers.Count; junior++)
        {
            foreach (var senior in tiers.Take(junior))
            {
                var hidden = senior.EffectiveDiscountOverPct <= tiers[junior].EffectiveDiscountOverPct
                    || senior.NetTotalAtLeast <= tiers[junior].NetTotalAtLeast;
                Require(!hidden, $"tier {senior.ApproverRole} is senior to {tiers[junior].ApproverRole} "
                    + "but its limit is not higher");
            }
        }
    }

    private static void Require(bool condition, string problem)
    {
        if (!condition) throw new InvalidDataException($"The approval rules are not valid: {problem}.");
    }
}

/// <summary>Applies when either limit is passed.</summary>
public sealed record ApprovalTier
{
    public required string ApproverRole { get; init; }

    /// <summary>When several tiers match, the highest seniority decides. The order in the file does not matter.</summary>
    public required int Seniority { get; init; }

    /// <summary>When true, the approver must belong to the customer's region.</summary>
    public bool MatchCustomerRegion { get; init; }

    public decimal? EffectiveDiscountOverPct { get; init; }
    public decimal? NetTotalAtLeast { get; init; }
}
