using System.Text.Json;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Tests;

public class DataLoadingTests
{
    [Fact]
    public void Loads_every_row_of_the_export()
    {
        var data = ReferenceDataLoader.Load(TestData.Folder);

        Assert.Equal(200, data.Products.Count);
        Assert.Equal(10, data.Customers.Count);
        Assert.Equal(128, data.ContractPrices.Count);
        Assert.Equal(8, data.Approvers.Count);
        Assert.Equal(DateTimeOffset.Parse("2026-10-11T02:00:00-05:00"), data.ExportedAt);
    }

    [Fact]
    public void Maps_values_and_empty_columns()
    {
        var data = ReferenceDataLoader.Load(TestData.Folder);

        Assert.Equal(
            new Approver("U02", "Tom Becker", "regional_manager", "Central", "U04",
                new DateOnly(2026, 10, 12), new DateOnly(2026, 10, 16)),
            data.Approvers["U02"]);
        Assert.Null(data.Approvers["U05"].BackupApproverId);
        Assert.Null(data.Approvers["U05"].OutOfOfficeFrom);

        var discontinued = data.Products["RL150432"];
        Assert.Equal(("discontinued", "RL120374", 10.80m),
            (discontinued.Status, discontinued.ReplacedBy, discontinued.ListPrice));

        Assert.Contains(
            new ContractPrice("C1003", "RL171482", 6.89m, new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)),
            data.ContractPrices);
    }

    [Theory]
    [InlineData("C1,P1,abc,2026-01-01,2026-12-31", "contract_price")]
    [InlineData("C1,P1,-5.00,2026-01-01,2026-12-31", "contract_price")]
    [InlineData("C1,P1,\"1,50\",2026-01-01,2026-12-31", "contract_price")]
    [InlineData("C1,P1,5.00,01/02/2026,2026-12-31", "valid_from")]
    [InlineData("C1,,5.00,2026-01-01,2026-12-31", "part_number")]
    public void Rejects_a_malformed_row_and_names_the_column(string row, string column)
    {
        var copy = Directory.CreateTempSubdirectory("ridgeline-tests-");
        try
        {
            var folder = copy.CreateSubdirectory("reporting_db").FullName;
            foreach (var file in Directory.GetFiles(Path.Combine(TestData.Folder, "reporting_db")))
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(folder, "contract_prices.csv"),
                $"customer_id,part_number,contract_price,valid_from,valid_to\n{row}\n");

            var error = Assert.Throws<InvalidDataException>(() => ReferenceDataLoader.Load(copy.FullName));

            Assert.Contains($"contract_prices.csv, row 2: {column}", error.Message);
        }
        finally
        {
            copy.Delete(recursive: true);
        }
    }

    [Fact]
    public void Loads_the_drafts_in_file_order()
    {
        var drafts = DraftQuoteLoader.Load(TestData.Folder);

        Assert.Equal(Enumerable.Range(24101, 10).Select(number => $"DQ-{number}"), drafts.Select(draft => draft.DraftId));

        var draft = drafts[4];
        Assert.Equal(("RFQ-1013", "C1004", "S02", 5m),
            (draft.RfqId, draft.CustomerId, draft.PreparedBy, draft.ProposedDiscountPct));
        Assert.Equal(DateTimeOffset.Parse("2026-10-12T08:41:00-05:00"), draft.CreatedAt);
        Assert.Equal((3, "RL195561", 1, 0.62m),
            (draft.Lines[2].Line, draft.Lines[2].PartNumber, draft.Lines[2].Quantity, draft.Lines[2].ExtractionConfidence));
        Assert.Equal("resubmitted by extraction service after a timeout", drafts[9].Note);
    }

    [Fact]
    public void Rejects_a_draft_with_a_missing_field() =>
        Assert.Throws<JsonException>(() => DraftQuoteLoader.Parse("""{"drafts":[{"draft_id":"DQ-1"}]}"""));
}
