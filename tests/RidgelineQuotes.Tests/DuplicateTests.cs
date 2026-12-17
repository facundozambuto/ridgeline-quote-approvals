using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Duplicates;
using RidgelineQuotes.Api.Rules;

namespace RidgelineQuotes.Tests;

public class DuplicateTests
{
    private static readonly DuplicateDetector Detector = new(ApprovalRules.Load(TestData.RulesPath));
    private static readonly DraftQuote Original = Draft("DQ-1", 0, ("P1", 2, "EA"), ("P2", 3, "BX"));

    [Fact]
    public void Only_the_last_sample_is_a_duplicate()
    {
        var received = new List<ReceivedDraft>();
        var duplicates = new List<(string, string?)>();

        foreach (var draft in DraftQuoteLoader.Load(TestData.Folder).OrderBy(draft => draft.CreatedAt))
        {
            var result = Detector.Classify(draft, received);
            if (result.Kind != SubmissionKind.New) duplicates.Add((draft.DraftId, result.DuplicateOf));
            Assert.Empty(result.Flags);
            received.Add(new ReceivedDraft(draft, result.DuplicateOf));
        }

        Assert.Equal([("DQ-24110", "DQ-24102")], duplicates);
    }

    [Theory]
    [InlineData(0, SubmissionKind.Duplicate)]
    [InlineData(24, SubmissionKind.Duplicate)]
    [InlineData(24.001, SubmissionKind.New)]
    [InlineData(-1, SubmissionKind.Duplicate)] // arrived out of order
    [InlineData(-24.001, SubmissionKind.New)]
    public void Duplicates_must_be_within_the_window(double hours, SubmissionKind kind) =>
        Assert.Equal(kind, Classify(Original with { DraftId = "DQ-2", CreatedAt = Original.CreatedAt.AddHours(hours) }).Kind);

    [Fact]
    public void Line_order_numbers_and_descriptions_do_not_matter()
    {
        var draft = Draft("DQ-2", 1, ("p2 ", 3, "bx"), ("P1", 2, "EA"));
        draft = draft with { Lines = draft.Lines.Select(line => line with { Description = "Other text" }).ToList() };

        Assert.Equal((SubmissionKind.Duplicate, "DQ-1"), (Classify(draft).Kind, Classify(draft).DuplicateOf));
    }

    public static TheoryData<DraftQuote> Different => new()
    {
        Draft("DQ-2", 1, ("P1", 2, "EA"), ("P2", 4, "BX")),
        Draft("DQ-2", 1, ("P1", 2, "EA"), ("P2", 3, "EA")),
        Draft("DQ-2", 1, ("P1", 2, "EA")),
        Draft("DQ-2", 1, ("P1", 2, "EA"), ("P2", 3, "BX"), ("P2", 3, "BX")),
        Draft("DQ-2", 1, ("P1", 2, "EA"), ("P2", 3, "BX")) with { RfqId = "RFQ-2" }
    };

    [Theory]
    [MemberData(nameof(Different), DisableDiscoveryEnumeration = true)]
    public void Other_lines_or_another_rfq_make_a_new_quote(DraftQuote draft) =>
        Assert.Equal(SubmissionKind.New, Classify(draft).Kind);

    [Fact]
    public void A_duplicate_of_a_duplicate_points_to_the_original()
    {
        // 30 hours after the original, but only 10 after its duplicate.
        var second = new ReceivedDraft(Original with { DraftId = "DQ-2", CreatedAt = Original.CreatedAt.AddHours(20) }, "DQ-1");
        var third = Original with { DraftId = "DQ-3", CreatedAt = Original.CreatedAt.AddHours(30) };

        var result = Detector.Classify(third, [new ReceivedDraft(Original), second]);

        Assert.Equal((SubmissionKind.Duplicate, "DQ-1"), (result.Kind, result.DuplicateOf));
    }

    [Fact]
    public void A_duplicate_with_another_discount_or_customer_is_flagged()
    {
        var result = Classify(Original with { DraftId = "DQ-2", ProposedDiscountPct = 12.5m, CustomerId = "C2" });

        Assert.Equal(SubmissionKind.Duplicate, result.Kind);
        Assert.Equal(
            [
                new ReviewFlag(null, "duplicate proposes a 12.5% discount, DQ-1 proposed 10%"),
                new ReviewFlag(null, "duplicate is for customer C2, DQ-1 is for C1")
            ],
            result.Flags);
    }

    [Fact]
    public void The_same_draft_sent_again_is_a_retry()
    {
        var again = Original with { CreatedAt = Original.CreatedAt.AddMinutes(5), Note = "resubmitted", ProposedDiscountPct = 10.0m };

        Assert.Equal(SubmissionKind.Retry, Classify(again).Kind);
        Assert.Null(Classify(again).DuplicateOf);
        Assert.Equal("DQ-0", Detector.Classify(again, [new ReceivedDraft(Original, "DQ-0")]).DuplicateOf);
    }

    public static TheoryData<DraftQuote> Changed => new()
    {
        Original with { ProposedDiscountPct = 11 },
        Original with { CustomerId = "C2" },
        Original with { RfqId = "RFQ-2" },
        Original with { PreparedBy = "S02" },
        Original with { Lines = [Original.Lines[0] with { Quantity = 9 }, Original.Lines[1]] },
        Original with { Lines = [Original.Lines[0] with { ExtractionConfidence = 0.5m }, Original.Lines[1]] }
    };

    [Theory]
    [MemberData(nameof(Changed), DisableDiscoveryEnumeration = true)]
    public void A_known_draft_id_with_other_content_is_a_conflict(DraftQuote draft) =>
        Assert.Equal(SubmissionKind.Conflict, Classify(draft).Kind);

    private static Submission Classify(DraftQuote draft) => Detector.Classify(draft, [new ReceivedDraft(Original)]);

    private static DraftQuote Draft(string id, double hours, params (string Part, int Quantity, string Unit)[] lines) => new()
    {
        DraftId = id, RfqId = "RFQ-1", CustomerId = "C1", PreparedBy = "S01", ProposedDiscountPct = 10,
        CreatedAt = DateTimeOffset.Parse("2026-10-12T08:00:00-05:00").AddHours(hours),
        Lines = lines.Select((line, index) => new DraftLine
        {
            Line = index + 1, PartNumber = line.Part, Description = "Test part",
            Quantity = line.Quantity, Unit = line.Unit, ExtractionConfidence = 1
        }).ToList()
    };
}
