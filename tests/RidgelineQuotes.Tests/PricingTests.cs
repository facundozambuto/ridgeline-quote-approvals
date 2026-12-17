using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Pricing;

namespace RidgelineQuotes.Tests;

public class PricingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-12T09:30:00-05:00");
    private static readonly PricingRules Rules = new(TimeSpan.FromHours(36));
    private static readonly DateOnly Today = new(2026, 10, 12);

    // Expected values were calculated from the CSV files independently of this service.
    [Theory]
    [InlineData("DQ-24101", "435.23", "8.00")]
    [InlineData("DQ-24102", "132.46", "18.00")]
    [InlineData("DQ-24103", "728.80", "26.22")]
    [InlineData("DQ-24104", "2191.00", "30.00")]
    [InlineData("DQ-24105", "471.20", "5.00")]
    [InlineData("DQ-24106", "47652.00", "5.00")]
    [InlineData("DQ-24107", "456.54", "15.38")]
    [InlineData("DQ-24108", "1517.40", "10.00")]
    [InlineData("DQ-24109", "1409.86", "18.36")]
    [InlineData("DQ-24110", "132.46", "18.00")]
    public void Prices_the_sample_drafts(string draftId, string net, string discount)
    {
        var service = new PricingService(ReferenceDataLoader.Load(TestData.Folder), Rules, new FixedTimeProvider(Now));

        var quote = service.Price(DraftQuoteLoader.Load(TestData.Folder).Single(draft => draft.DraftId == draftId));

        Assert.Equal(Number(net), quote.Totals!.RoundedNet);
        Assert.Equal(Number(discount), quote.Totals.RoundedEffectiveDiscountPct);
        Assert.Equal(
            draftId == "DQ-24107" ? [new ReviewFlag(1, "contract price expired on 2025-12-31, list price used")] : [],
            quote.Flags);
    }

    [Fact]
    public void Applies_the_discount_on_top_of_the_contract_price()
    {
        var quote = Price(Draft(10, Line("P1", 2)), Contract(80, Today, Today));

        Assert.Equal(PriceSource.Contract, Assert.Single(quote.Lines).Source);
        Assert.Equal(new QuoteTotals(144, 200), quote.Totals);
        Assert.Equal(28, quote.Totals!.EffectiveDiscountPct);
        Assert.Empty(quote.Flags);
    }

    [Theory]
    [InlineData(-10, -1, 100, "contract price expired on 2026-10-11, list price used")]
    [InlineData(-10, 0, 80, null)]
    [InlineData(0, 10, 80, null)]
    [InlineData(1, 10, 100, null)]
    public void Uses_the_contract_only_while_it_is_valid(int from, int to, int unitPrice, string? reason)
    {
        var quote = Price(Draft(0, Line("P1")), Contract(80, Today.AddDays(from), Today.AddDays(to)));

        Assert.Equal(unitPrice, Assert.Single(quote.Lines).UnitPrice);
        Assert.Equal(reason, quote.Flags.SingleOrDefault()?.Reason);
    }

    [Fact]
    public void A_renewed_contract_is_not_flagged_as_expired()
    {
        var quote = Price(Draft(0, Line("P1")),
            Contract(70, Today.AddYears(-1), Today.AddDays(-1)), Contract(80, Today, Today.AddYears(1)));

        Assert.Equal(80, Assert.Single(quote.Lines).UnitPrice);
        Assert.Empty(quote.Flags);
    }

    [Fact]
    public void Rounds_only_the_totals()
    {
        // Each line is worth 0.335 after the discount. Rounding per line would give 1.02.
        var quote = Price(Draft(50, Line("CHEAP"), Line("CHEAP"), Line("CHEAP")));

        Assert.Equal(1.005m, quote.Totals!.Net);
        Assert.Equal(1.01m, quote.Totals.RoundedNet);
    }

    [Fact]
    public void A_discontinued_part_is_priced_and_flagged_with_its_replacement()
    {
        var quote = Price(Draft(0, Line("OLD")));

        Assert.Equal(50, quote.Totals!.Net);
        Assert.Equal([new ReviewFlag(1, "part OLD is discontinued, replaced by P1")], quote.Flags);
    }

    public static TheoryData<DraftQuote, int?, string> Unpriceable => new()
    {
        { Draft(0, Line("P1"), Line("NOPE")), 2, "part NOPE not found in the product list" },
        { Draft(0, Line("P1")) with { CustomerId = "C9" }, null, "customer C9 not found" },
        { Draft(100.5m, Line("P1")), null, "proposed discount 100.5% is not between 0 and 100" },
        { Draft(-1, Line("P1")), null, "proposed discount -1% is not between 0 and 100" },
        { Draft(0, Line("P1", 0)), 1, "quantity 0 is not valid" },
        { Draft(0, Line("P1") with { Unit = "BX" }), 1, "unit BX does not match the product unit EA" },
        { Draft(0, Line("FREE")), null, "quote total at list price is zero" },
        { Draft(0), null, "quote total at list price is zero" }
    };

    [Theory]
    [MemberData(nameof(Unpriceable), DisableDiscoveryEnumeration = true)]
    public void Gives_no_totals_instead_of_guessing(DraftQuote draft, int? line, string reason)
    {
        var quote = Price(draft);

        Assert.Null(quote.Totals);
        Assert.Equal([new ReviewFlag(line, reason)], quote.Flags);
    }

    [Fact]
    public void Does_not_choose_between_conflicting_contracts()
    {
        var quote = Price(Draft(0, Line("P1")), Contract(80, Today, Today), Contract(70, Today, Today));

        Assert.Null(quote.Totals);
        Assert.Equal([new ReviewFlag(1, "more than one contract price is valid today")], quote.Flags);
    }

    [Theory]
    [InlineData("2026-10-11T02:00:00-05:00", false)] // the sample export, 31.5 hours old
    [InlineData("2026-10-10T21:30:00-05:00", false)] // exactly 36 hours
    [InlineData("2026-10-10T21:29:59-05:00", true)]
    public void Flags_an_export_older_than_the_limit(string exportedAt, bool flagged)
    {
        var quote = Price(Draft(0, Line("P1")), DateTimeOffset.Parse(exportedAt));

        Assert.Equal(100, quote.Totals!.Net);
        Assert.Equal(flagged ? [new ReviewFlag(null, "reporting export older than 36 hours")] : [], quote.Flags);
    }

    private static PricedQuote Price(DraftQuote draft, params ContractPrice[] contracts) => Price(draft, Now, contracts);

    private static PricedQuote Price(DraftQuote draft, DateTimeOffset exportedAt, params ContractPrice[] contracts)
    {
        var data = new ReferenceData(
            new[] { Product("P1", 100), Product("CHEAP", 0.67m), Product("FREE", 0),
                    Product("OLD", 50) with { Status = "discontinued", ReplacedBy = "P1" } }
                .ToDictionary(product => product.PartNumber),
            new Dictionary<string, Customer> { ["C1"] = new("C1", "Customer", "West", "standard") },
            contracts,
            new Dictionary<string, Approver>(),
            exportedAt);
        return new PricingService(data, Rules, new FixedTimeProvider(Now)).Price(draft);
    }

    private static Product Product(string part, decimal price) =>
        new(part, "Test part", "Test", "EA", price, "active", null, "DAL");

    private static ContractPrice Contract(decimal price, DateOnly from, DateOnly to) => new("C1", "P1", price, from, to);

    private static DraftLine Line(string part, int quantity = 1) => new()
    {
        Line = 0, PartNumber = part, Description = "Test part", Quantity = quantity, Unit = "EA", ExtractionConfidence = 1
    };

    private static DraftQuote Draft(decimal discount, params DraftLine[] lines) => new()
    {
        DraftId = "DQ-1", RfqId = "RFQ-1", CustomerId = "C1", CreatedAt = Now, PreparedBy = "S01",
        ProposedDiscountPct = discount,
        Lines = lines.Select((line, index) => line with { Line = index + 1 }).ToList()
    };

    private static decimal Number(string value) => decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}

public class PricingRegistrationTests(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory)
    : IClassFixture<Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>>
{
    [Fact]
    public void The_app_provides_pricing_with_the_36_hour_export_limit()
    {
        Assert.NotNull(factory.Services.GetService(typeof(PricingService)));
        Assert.Equal(new PricingRules(TimeSpan.FromHours(36)), factory.Services.GetService(typeof(PricingRules)));
    }
}
