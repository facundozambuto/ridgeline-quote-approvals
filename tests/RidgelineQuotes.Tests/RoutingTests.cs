using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Extraction;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Routing;
using RidgelineQuotes.Api.Rules;

namespace RidgelineQuotes.Tests;

public class RoutingTests
{
    private static readonly FixedTimeProvider Clock = new(DateTimeOffset.Parse("2026-10-12T09:30:00-05:00"));
    private static readonly DateOnly Today = new(2026, 10, 12);
    private static readonly ApprovalRules Rules = ApprovalRules.Load(TestData.RulesPath);
    private static readonly ReferenceData Data = ReferenceDataLoader.Load(TestData.Folder);

    [Theory]
    [InlineData("DQ-24101", null)]
    [InlineData("DQ-24102", "U01")]
    [InlineData("DQ-24103", "U05")]
    [InlineData("DQ-24104", "U05")]
    [InlineData("DQ-24105", null)]
    [InlineData("DQ-24106", "U04")] // U02 is out of office
    [InlineData("DQ-24107", "U01")]
    [InlineData("DQ-24108", null)]
    [InlineData("DQ-24109", "U04")] // U02 is out of office
    public void Routes_the_sample_drafts(string draftId, string? approverId)
    {
        var draft = DraftQuoteLoader.Load(TestData.Folder).Single(draft => draft.DraftId == draftId);
        var priced = new PricingService(Data, new PricingRules(TimeSpan.FromHours(36)), Clock).Price(draft);

        AssertRoute(approverId, Route(priced.Totals));

        ApprovalRoute Route(QuoteTotals? totals) => new ApprovalRouter(Data, Rules, Clock).Route(draft.CustomerId, totals);
    }

    // C1002 belongs to West: U01 is its regional manager and U05 the VP of Sales.
    [Theory]
    [InlineData("85", "100", null)]             // exactly 15%
    [InlineData("84.999", "100", "U01")]        // 15.001%, shown as 15.00
    [InlineData("75", "100", "U01")]            // exactly 25%
    [InlineData("74.999", "100", "U05")]
    [InlineData("24999.999", "24999.999", null)] // shown as 25,000.00
    [InlineData("25000", "25000", "U01")]
    [InlineData("30000", "50000", "U05")]       // the discount outranks the amount
    public void Applies_each_tier_at_its_exact_limit(string net, string list, string? approverId)
    {
        var totals = new QuoteTotals(Number(net), Number(list));

        AssertRoute(approverId, new ApprovalRouter(Data, Rules, Clock).Route("C1002", totals));
    }

    [Theory]
    [InlineData(0, 0, "B")]
    [InlineData(-5, 0, "B")]
    [InlineData(0, 5, "B")]
    [InlineData(1, 5, "A")]
    [InlineData(-5, -1, "A")]
    [InlineData(0, null, "B")]  // no return date yet
    [InlineData(null, 0, "B")]
    [InlineData(null, null, "A")]
    public void Uses_the_backup_only_while_the_approver_is_out(int? from, int? to, string approverId)
    {
        var route = RouteToVp(
            Vp("A", "B") with { OutOfOfficeFrom = Day(from), OutOfOfficeTo = Day(to) },
            Vp("B") with { Role = "other" });

        AssertRoute(approverId, route);

        static DateOnly? Day(int? offset) => offset is { } days ? Today.AddDays(days) : null;
    }

    [Fact]
    public void Follows_the_chain_when_the_backup_is_also_out() =>
        AssertRoute("C", RouteToVp(Out(Vp("A", "B")), Out(Vp("B", "C") with { Role = "other" }), Vp("C") with { Role = "other" }));

    public static TheoryData<Approver[]> NobodyAvailable => new()
    {
        new[] { Out(Vp("A")) },
        new[] { Out(Vp("A", "GONE")) },
        new[] { Out(Vp("A", "B")), Out(Vp("B", "A") with { Role = "other" }) } // loop
    };

    [Theory]
    [MemberData(nameof(NobodyAvailable), DisableDiscoveryEnumeration = true)]
    public void Flags_a_quote_nobody_can_approve(Approver[] approvers) =>
        AssertUnassigned("approver A is out of office and no backup is available", RouteToVp(approvers));

    [Fact]
    public void Does_not_guess_when_the_approver_is_missing_or_ambiguous()
    {
        AssertUnassigned("0 approvers found for role vp_sales, expected 1", RouteToVp());
        AssertUnassigned("2 approvers found for role vp_sales, expected 1", RouteToVp(Vp("A"), Vp("B")));
    }

    [Fact]
    public void Flags_a_customer_that_is_no_longer_in_the_export() =>
        AssertUnassigned("customer GONE not found",
            new ApprovalRouter(Data, Rules, Clock).Route("GONE", new QuoteTotals(80, 100)));

    [Fact]
    public void A_quote_without_totals_is_not_routed()
    {
        var route = new ApprovalRouter(Data, Rules, Clock).Route("UNKNOWN", null);

        Assert.Equal(ApprovalRequirement.Undetermined, route.Requirement);
        Assert.Null(route.ApproverId);
    }

    [Fact]
    public void The_limits_come_from_the_rules_file()
    {
        var strict = ApprovalRules.Parse(File.ReadAllText(TestData.RulesPath).Replace(": 15,", ": 5,"));

        AssertRoute("U01", new ApprovalRouter(Data, strict, Clock).Route("C1002", new QuoteTotals(94, 100)));
    }

    [Theory]
    [InlineData("\"export_max_age_hours\": 36", "\"export_max_age_hours\": 0")]
    [InlineData("\"stock_max_age_hours\": 24", "\"stock_max_age_hours\": -1")]
    [InlineData("\"duplicate_window_hours\": 24", "\"duplicate_window_hours\": 0")]
    [InlineData("\"quote_specialist\"", "\"\"")]
    [InlineData("0.85", "85")]
    [InlineData("net_total_at_least", "net_total_atleast")]
    [InlineData("\"min_extraction_confidence\": 0.85,", "")]
    [InlineData("\"vp_sales\"", "\"\"")]
    [InlineData("_over_pct\": 25", "_over_pct\": 100")]
    [InlineData("_over_pct\": 15", "_over_pct\": -1")]
    [InlineData("_over_pct\": 15", "_over_pct\": 25")] // same limit as the VP
    [InlineData("_over_pct\": 25", "_over_pct\": 10")] // the VP would take the manager's quotes
    [InlineData("25000", "0")]
    [InlineData("\"seniority\": 2", "\"seniority\": 1")] // equal
    [InlineData("\"seniority\": 2", "\"seniority\": 0")] // the manager would take the VP's quotes
    [InlineData("\"seniority\": 2,", "")]
    [InlineData(",\r\n      \"effective_discount_over_pct\": 25", "")]
    public void Rejects_an_invalid_rules_file(string text, string replacement)
    {
        var valid = File.ReadAllText(TestData.RulesPath).ReplaceLineEndings("\r\n");
        Assert.Contains(text, valid);

        Assert.Throws<InvalidDataException>(() => ApprovalRules.Parse(valid.Replace(text, replacement)));
    }

    [Fact]
    public void The_order_of_the_tiers_in_the_file_does_not_matter()
    {
        // A manager tier without a discount limit cannot be compared with the VP tier by its limits.
        var rules = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(TestData.RulesPath))!;
        var tiers = rules["approval_tiers"]!.AsArray();
        var senior = tiers[0];
        tiers.RemoveAt(0);
        tiers.Add(senior);
        tiers[0]!.AsObject().Remove("effective_discount_over_pct");

        var router = new ApprovalRouter(Data, ApprovalRules.Parse(rules.ToJsonString()), Clock);

        AssertRoute("U05", router.Route("C1002", new QuoteTotals(30000, 50000)));
        AssertRoute("U01", router.Route("C1002", new QuoteTotals(30000, 30000)));
    }

    [Fact]
    public void Accepts_a_policy_change_that_keeps_the_order()
    {
        var rules = ApprovalRules.Parse(File.ReadAllText(TestData.RulesPath).Replace("_over_pct\": 25", "_over_pct\": 26"));

        AssertRoute("U01", new ApprovalRouter(Data, rules, Clock).Route("C1002", new QuoteTotals(74.5m, 100)));
    }

    [Fact]
    public void Flags_lines_with_low_extraction_confidence()
    {
        var flags = DraftQuoteLoader.Load(TestData.Folder)
            .SelectMany(draft => ExtractionCheck.Check(draft, Rules).Select(flag => (draft.DraftId, flag.Line, flag.Reason)));

        Assert.Equal(
            [("DQ-24105", 3, "extraction confidence 0.62"), ("DQ-24109", 3, "extraction confidence 0.79")],
            flags);
    }

    [Theory]
    [InlineData("0.85", null)]
    [InlineData("0.849", "extraction confidence 0.849")]
    public void The_confidence_limit_itself_is_accepted(string confidence, string? reason)
    {
        var sample = DraftQuoteLoader.Load(TestData.Folder)[0];
        var draft = sample with { Lines = [sample.Lines[0] with { ExtractionConfidence = Number(confidence) }] };

        Assert.Equal(reason, ExtractionCheck.Check(draft, Rules).SingleOrDefault()?.Reason);
    }

    private static void AssertRoute(string? approverId, ApprovalRoute route)
    {
        Assert.Equal(approverId is null ? ApprovalRequirement.SpecialistOnly : ApprovalRequirement.ApproverRequired, route.Requirement);
        Assert.Equal(approverId, route.ApproverId);
        Assert.Empty(route.Flags);
    }

    private static void AssertUnassigned(string reason, ApprovalRoute route)
    {
        Assert.Equal(ApprovalRequirement.ApproverRequired, route.Requirement);
        Assert.Null(route.ApproverId);
        Assert.Equal([new ReviewFlag(null, reason)], route.Flags);
    }

    private static ApprovalRoute RouteToVp(params Approver[] approvers) =>
        new ApprovalRouter(Data with { Approvers = approvers.ToDictionary(approver => approver.ApproverId) }, Rules, Clock)
            .Route("C1002", new QuoteTotals(50, 100));

    private static Approver Vp(string id, string? backup = null) => new(id, id, "vp_sales", "ALL", backup, null, null);

    private static Approver Out(Approver approver) => approver with { OutOfOfficeFrom = Today, OutOfOfficeTo = Today };

    private static decimal Number(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
