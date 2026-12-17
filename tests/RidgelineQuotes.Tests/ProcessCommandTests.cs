using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Persistence;
using RidgelineQuotes.Api.Processing;
using RidgelineQuotes.Api.Stock;

namespace RidgelineQuotes.Tests;

public sealed class ProcessCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ridgeline-tests-").FullName;
    private readonly WebApplicationFactory<Program> _factory;

    public ProcessCommandTests() =>
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton(new QuoteDatabase(Path.Combine(_folder, "quotes.db")));
            services.AddHttpClient<StockApiClient>().ConfigurePrimaryHttpMessageHandler(() => new SampleStockApi());
        }));

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Writes_the_sample_results_in_the_specified_format()
    {
        const string expected = """
            [
              {"draft_id":"DQ-24101","status":"specialist_only","net_total":435.23,"effective_discount_pct":8,"approver_id":null,"specialist_review_flags":[],"duplicate_of":null},
              {"draft_id":"DQ-24102","status":"approver_required","net_total":132.46,"effective_discount_pct":18,"approver_id":"U01","specialist_review_flags":[],"duplicate_of":null},
              {"draft_id":"DQ-24103","status":"approver_required","net_total":728.80,"effective_discount_pct":26.22,"approver_id":"U05","specialist_review_flags":[{"line":3,"reason":"part RL120374 not found in the stock API"}],"duplicate_of":null},
              {"draft_id":"DQ-24104","status":"approver_required","net_total":2191.00,"effective_discount_pct":30,"approver_id":"U05","specialist_review_flags":[{"line":1,"reason":"stock reading older than 24 hours"}],"duplicate_of":null},
              {"draft_id":"DQ-24105","status":"specialist_only","net_total":471.20,"effective_discount_pct":5,"approver_id":null,"specialist_review_flags":[{"line":3,"reason":"extraction confidence 0.62"}],"duplicate_of":null},
              {"draft_id":"DQ-24106","status":"approver_required","net_total":47652.00,"effective_discount_pct":5,"approver_id":"U04","specialist_review_flags":[],"duplicate_of":null},
              {"draft_id":"DQ-24107","status":"approver_required","net_total":456.54,"effective_discount_pct":15.38,"approver_id":"U01","specialist_review_flags":[{"line":1,"reason":"contract price expired on 2025-12-31, list price used"}],"duplicate_of":null},
              {"draft_id":"DQ-24108","status":"specialist_only","net_total":1517.40,"effective_discount_pct":10,"approver_id":null,"specialist_review_flags":[{"line":1,"reason":"out of stock in all warehouses"}],"duplicate_of":null},
              {"draft_id":"DQ-24109","status":"approver_required","net_total":1409.86,"effective_discount_pct":18.36,"approver_id":"U04","specialist_review_flags":[{"line":3,"reason":"extraction confidence 0.79"},{"line":6,"reason":"stock reading older than 24 hours"}],"duplicate_of":null},
              {"draft_id":"DQ-24110","status":"duplicate","net_total":132.46,"effective_discount_pct":18,"approver_id":null,"specialist_review_flags":[],"duplicate_of":"DQ-24102"}
            ]
            """;

        var written = await RunAsync(DraftQuoteLoader.Load(TestData.Folder));

        // Comparing the text also checks the order of the fields and the number format.
        Assert.Equal(JsonNode.Parse(expected)!.ToJsonString(), JsonNode.Parse(written)!.ToJsonString());
    }

    [Fact]
    public async Task Keeps_the_order_of_the_file_but_the_later_draft_is_the_duplicate()
    {
        var reversed = DraftQuoteLoader.Load(TestData.Folder).Reverse().ToList();

        var results = JsonNode.Parse(await RunAsync(reversed))!.AsArray();

        Assert.Equal(reversed.Select(draft => draft.DraftId), results.Select(result => (string?)result!["draft_id"]));
        Assert.Equal("DQ-24102", (string?)results[0]!["duplicate_of"]);
    }

    [Fact]
    public async Task A_quote_that_cannot_be_priced_has_null_amounts()
    {
        var draft = DraftQuoteLoader.Load(TestData.Folder)[1] with { CustomerId = "C9999" };

        var result = JsonNode.Parse(await RunAsync([draft]))![0]!;

        Assert.Equal("specialist_only", (string?)result["status"]);
        Assert.Null(result["net_total"]);
        Assert.Null(result["effective_discount_pct"]);
        Assert.Equal("""[{"line":null,"reason":"customer C9999 not found"}]""", result["specialist_review_flags"]!.ToJsonString());
    }

    private async Task<string> RunAsync(IReadOnlyList<DraftQuote> drafts)
    {
        var output = Path.Combine(_folder, "outputs", "results.json");
        await ProcessCommand.RunAsync(_factory.Services, drafts, output);
        return await File.ReadAllTextAsync(output);
    }
}
