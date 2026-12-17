using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Persistence;
using RidgelineQuotes.Api.Quotes;
using RidgelineQuotes.Api.Routing;
using RidgelineQuotes.Api.Rules;
using RidgelineQuotes.Api.Stock;

namespace RidgelineQuotes.Tests;

/// <summary>Drives the workflow through HTTP, with a new database per test and stock from the sample fixture.</summary>
public sealed class QuoteApiTests : IDisposable
{
    private static readonly JsonArray Samples = JsonNode.Parse(
        File.ReadAllText(Path.Combine(TestData.Folder, "draft_quotes.json")))!["drafts"]!.AsArray();

    private readonly string _databasePath = Path.Combine(
        Directory.CreateTempSubdirectory("ridgeline-tests-").FullName, "quotes.db");
    private readonly SampleStockApi _stock = new();
    private readonly AdjustableClock _clock = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public QuoteApiTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host.ConfigureTestServices(services =>
        {
            services.AddSingleton(new QuoteDatabase(_databasePath));
            services.AddSingleton<TimeProvider>(_clock);
            services.AddSingleton(new StockRetryOptions { BaseDelay = TimeSpan.FromMilliseconds(1) });
            services.AddHttpClient<StockApiClient>().ConfigurePrimaryHttpMessageHandler(() => _stock);
        }));
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(Path.GetDirectoryName(_databasePath)!, recursive: true);
    }

    [Theory]
    [InlineData("DQ-24101", "pending_final_approver", null)]
    [InlineData("DQ-24102", "pending_approver", "U01")]
    [InlineData("DQ-24103", "needs_specialist_review", "U05")]
    [InlineData("DQ-24105", "needs_specialist_review", null)]
    [InlineData("DQ-24106", "pending_approver", "U04")]
    public async Task A_new_quote_starts_at_the_right_stage(string draftId, string status, string? approverId)
    {
        var response = await SubmitAsync(Sample(draftId));
        var quote = await BodyAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal((status, approverId), (Text(quote, "status"), Text(quote, "approver_id")));
    }

    [Fact]
    public async Task A_quote_passes_through_every_stage()
    {
        await SubmitAsync(Sample("DQ-24109")); // flagged, over 15%, prepared by S03

        Assert.Equal("pending_approver", await DecideAsync("DQ-24109", "approve", "S03", "Checked with the customer"));
        Assert.Equal("pending_final_approver", await DecideAsync("DQ-24109", "approve", "U04"));
        Assert.Equal("approved", await DecideAsync("DQ-24109", "approve", "S01"));

        var quote = await GetAsync("/quotes/DQ-24109");
        Assert.Equal(1409.86m, (decimal)quote["net_total"]!);
        Assert.Equal(18.36m, (decimal)quote["effective_discount_pct"]!);
        Assert.Equal(
            ["needs_specialist_review S03 approved", "pending_approver U04 approved", "pending_final_approver S01 approved"],
            quote["approvals"]!.AsArray().Select(item => $"{Text(item, "stage")} {Text(item, "user_id")} {Text(item, "decision")}"));

        var audit = (await GetAsync("/quotes/DQ-24109/audit")).AsArray();
        Assert.Equal(["draft_received", "approve", "approve", "approve"], audit.Select(entry => Text(entry, "action")));
        Assert.Contains("line 3: extraction confidence 0.79", Text(audit[0], "detail"));
        Assert.Equal(("S03", "Jordan Price", "quote_specialist", "Checked with the customer"),
            (Text(audit[1], "actor_id"), Text(audit[1], "actor_name"), Text(audit[1], "actor_role"), Text(audit[1], "comment")));
        Assert.Equal("""[{"field":"status","before":"needs_specialist_review","after":"pending_approver"}]""",
            audit[1]!["changes"]!.ToJsonString());
        Assert.Equal(DateTimeOffset.Parse("2026-10-12T09:30:00-05:00"), (DateTimeOffset)audit[1]!["at"]!);
    }

    [Theory]
    [InlineData("DQ-24105", "U01")] // review: not a specialist
    [InlineData("DQ-24106", "U02")] // approver: the manager is out, the quote went to U04
    [InlineData("DQ-24106", "U05")] // approver: not even someone more senior
    [InlineData("DQ-24106", "S01")] // approver: not a specialist
    [InlineData("DQ-24101", "U05")] // final: not a specialist
    [InlineData("DQ-24101", "S01")] // final: prepared the quote
    [InlineData("DQ-24101", "S99")] // unknown
    public async Task Who_cannot_decide_gets_403_and_leaves_a_trace(string draftId, string userId)
    {
        await SubmitAsync(Sample(draftId));
        var before = Text(await GetAsync($"/quotes/{draftId}"), "status");

        foreach (var action in new[] { "approve", "reject" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await PostDecisionAsync(draftId, action, userId)).StatusCode);

            var last = (await GetAsync($"/quotes/{draftId}/audit")).AsArray()[^1];
            Assert.Equal((action + "_refused", userId), (Text(last, "action"), Text(last, "actor_id")));
            Assert.NotNull(Text(last, "detail"));
        }
        var after = await GetAsync($"/quotes/{draftId}");
        Assert.Equal(before, Text(after, "status"));
        Assert.Empty(after["approvals"]!.AsArray());
    }

    [Theory]
    [InlineData("DQ-24105", "S02")] // review; the preparer may do it
    [InlineData("DQ-24102", "U01")]
    [InlineData("DQ-24101", "S02")]
    public async Task Whoever_decides_a_stage_can_reject_it(string draftId, string userId)
    {
        await SubmitAsync(Sample(draftId));

        Assert.Equal("rejected", await DecideAsync(draftId, "reject", userId, "Too low"));

        var last = (await GetAsync($"/quotes/{draftId}/audit")).AsArray()[^1];
        Assert.Equal(("reject", "Too low"), (Text(last, "action"), Text(last, "comment")));
        Assert.Equal(HttpStatusCode.Conflict, (await PostDecisionAsync(draftId, "approve", userId)).StatusCode);
    }

    [Fact]
    public async Task A_decision_needs_a_user_and_an_existing_quote()
    {
        await SubmitAsync(Sample("DQ-24101"));

        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.PostAsync("/quotes/DQ-24101/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostDecisionAsync("DQ-0", "approve", "S01")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/quotes/DQ-0")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/quotes/DQ-0/audit")).StatusCode);
    }

    [Fact]
    public async Task The_approver_is_chosen_again_after_the_review()
    {
        await SubmitAsync(Sample("DQ-24109"));
        _clock.Now = DateTimeOffset.Parse("2026-10-17T09:00:00-05:00"); // U02 is back

        Assert.Equal("pending_approver", await DecideAsync("DQ-24109", "approve", "S01"));

        Assert.Equal("U02", Text(await GetAsync("/quotes/DQ-24109"), "approver_id"));
        var changes = (await GetAsync("/quotes/DQ-24109/audit")).AsArray()[^1]!["changes"]!.AsArray();
        Assert.Equal("""{"field":"approver_id","before":"U04","after":"U02"}""", changes[1]!.ToJsonString());
    }

    [Fact]
    public async Task A_quote_for_an_unknown_customer_is_stored_for_review()
    {
        var draft = Sample("DQ-24102"); // 18% discount, which needs the manager of the customer's region
        draft["customer_id"] = "C9999";

        var response = await SubmitAsync(draft);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var quote = await BodyAsync(response);
        Assert.Equal(("needs_specialist_review", null), (Text(quote, "status"), Text(quote, "approver_id")));
        Assert.Equal("customer C9999 not found", Text(Assert.Single(quote["specialist_review_flags"]!.AsArray()), "reason"));
        Assert.Single((await GetAsync("/quotes/DQ-24102/audit")).AsArray());
    }

    [Fact]
    public async Task A_quote_without_a_price_can_only_be_rejected()
    {
        var draft = Sample("DQ-24101");
        draft["lines"]![0]!["part_number"] = "RL000000";
        var quote = await BodyAsync(await SubmitAsync(draft));

        Assert.Null(quote["net_total"]);
        Assert.Equal(HttpStatusCode.Conflict, (await PostDecisionAsync("DQ-24101", "approve", "S02")).StatusCode);
        Assert.Equal("rejected", await DecideAsync("DQ-24101", "reject", "S02"));
    }

    [Fact]
    public async Task A_duplicate_gets_no_approval_request_and_no_stock_call()
    {
        await SubmitAsync(Sample("DQ-24102"));
        var calls = _stock.Calls;

        var duplicate = await BodyAsync(await SubmitAsync(Sample("DQ-24110")));

        Assert.Equal(("duplicate", "DQ-24102", null),
            (Text(duplicate, "status"), Text(duplicate, "duplicate_of"), Text(duplicate, "approver_id")));
        Assert.Equal(calls, _stock.Calls);
        Assert.Equal(HttpStatusCode.Conflict, (await PostDecisionAsync("DQ-24110", "approve", "U01")).StatusCode);
    }

    [Fact]
    public async Task An_unavailable_stock_api_flags_the_quote_instead_of_blocking_it()
    {
        _stock.IsDown = true;

        var response = await SubmitAsync(Sample("DQ-24102"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var quote = await BodyAsync(response);
        Assert.Equal(("needs_specialist_review", "U01"), (Text(quote, "status"), Text(quote, "approver_id")));
        Assert.Equal("""[{"line":null,"reason":"stock unavailable after retries"}]""", quote["specialist_review_flags"]!.ToJsonString());
        Assert.Equal(132.46m, (decimal)quote["net_total"]!);
        Assert.Equal(5, _stock.Calls);
    }

    [Fact]
    public async Task Simultaneous_duplicates_create_one_approval_request()
    {
        var drafts = Enumerable.Range(1, 8).Select(number =>
        {
            var draft = Sample("DQ-24102");
            draft["draft_id"] = $"DQ-{number}";
            return draft;
        });

        var quotes = await Task.WhenAll(drafts.Select(async draft => await BodyAsync(await SubmitAsync(draft))));

        var original = Assert.Single(quotes, quote => Text(quote, "status") == "pending_approver");
        Assert.All(quotes.Where(quote => quote != original), quote =>
            Assert.Equal(("duplicate", Text(original, "draft_id")), (Text(quote, "status"), Text(quote, "duplicate_of"))));
    }

    [Fact]
    public async Task A_review_waits_when_nobody_can_approve_next()
    {
        await SubmitAsync(Sample("DQ-24109")); // needs U02, who is out, or the backup U04
        var services = _factory.Services;
        var rules = services.GetRequiredService<ApprovalRules>();
        var data = services.GetRequiredService<ReferenceData>();
        data = data with { Approvers = data.Approvers.Values.Where(approver => approver.ApproverId != "U04").ToDictionary(approver => approver.ApproverId) };
        var workflow = new QuoteWorkflow(services.GetRequiredService<QuoteDatabase>(), data, rules, new ApprovalRouter(data, rules, _clock), _clock);

        var result = workflow.Decide("DQ-24109", "S01", Decision.Approve, null);

        Assert.Equal(DecisionOutcome.NotPossible, result.Outcome);
        Assert.Contains("U02 is out of office and no backup is available", result.Problem);
        Assert.Equal("needs_specialist_review", Text(await GetAsync("/quotes/DQ-24109"), "status"));
        Assert.Equal("approve_refused", Text((await GetAsync("/quotes/DQ-24109/audit")).AsArray()[^1], "action"));
    }

    [Fact]
    public async Task A_retry_returns_the_quote_and_a_changed_draft_is_refused()
    {
        await SubmitAsync(Sample("DQ-24101"));
        var changed = Sample("DQ-24101");
        changed["proposed_discount_pct"] = 9;

        Assert.Equal(HttpStatusCode.OK, (await SubmitAsync(Sample("DQ-24101"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SubmitAsync(changed)).StatusCode);

        Assert.Equal(8m, (decimal)(await GetAsync("/quotes/DQ-24101"))["proposed_discount_pct"]!);
        Assert.Equal(["draft_received", "draft_resubmitted", "draft_conflict"],
            (await GetAsync("/quotes/DQ-24101/audit")).AsArray().Select(entry => Text(entry, "action")));
    }

    [Fact]
    public async Task Simultaneous_requests_create_one_quote_and_one_decision()
    {
        var submissions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SubmitAsync(Sample("DQ-24101"))));
        Assert.Single(submissions, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7, submissions.Count(response => response.StatusCode == HttpStatusCode.OK));

        var decisions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostDecisionAsync("DQ-24101", "approve", "S02")));
        Assert.Single(decisions, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal(7, decisions.Count(response => response.StatusCode == HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Lists_quotes_by_status()
    {
        foreach (var draft in Samples) await SubmitAsync(draft!.DeepClone());

        Assert.Equal(10, (await GetAsync("/quotes")).AsArray().Count);
        Assert.Equal(["DQ-24102", "DQ-24106"], await IdsAsync("pending_approver"));
        Assert.Equal(["DQ-24101"], await IdsAsync("pending_final_approver"));
        Assert.Equal(["DQ-24103", "DQ-24104", "DQ-24105", "DQ-24107", "DQ-24108", "DQ-24109"], await IdsAsync("needs_specialist_review"));
        Assert.Equal(["DQ-24110"], await IdsAsync("duplicate"));
        Assert.Empty(await IdsAsync("approved"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/quotes?status=pending")).StatusCode);

        async Task<IEnumerable<string?>> IdsAsync(string status) =>
            (await GetAsync($"/quotes?status={status}")).AsArray().Select(quote => Text(quote, "draft_id"));
    }

    [Theory]
    [InlineData("""{"draft_id":"DQ-1"}""")]
    [InlineData("not json")]
    public async Task Rejects_an_incomplete_draft(string body) =>
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.PostAsync("/quotes", new StringContent(body, System.Text.Encoding.UTF8, "application/json"))).StatusCode);

    [Theory]
    [InlineData("draft_id")]
    [InlineData("rfq_id")]
    [InlineData("customer_id")]
    [InlineData("prepared_by")]
    [InlineData("lines")]
    public async Task Rejects_explicit_nulls(string field)
    {
        var draft = Sample("DQ-24101");
        draft[field] = null;

        Assert.Equal(HttpStatusCode.BadRequest, (await SubmitAsync(draft)).StatusCode);
    }

    [Theory]
    [InlineData("UPDATE audit_log SET actor_id = 'X'")]
    [InlineData("DELETE FROM audit_log")]
    public async Task The_audit_log_cannot_be_changed(string sql)
    {
        await SubmitAsync(Sample("DQ-24101"));
        using var connection = new SqliteConnection($"Data Source={_databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;

        Assert.Contains("append-only", Assert.Throws<SqliteException>(() => command.ExecuteNonQuery()).Message);
    }

    private static JsonNode Sample(string draftId) =>
        Samples.Single(draft => Text(draft, "draft_id") == draftId)!.DeepClone();

    private Task<HttpResponseMessage> SubmitAsync(JsonNode draft) => _client.PostAsJsonAsync("/quotes", draft);

    private async Task<HttpResponseMessage> PostDecisionAsync(string draftId, string action, string userId, string? comment = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/quotes/{draftId}/{action}");
        request.Headers.Add("X-User-Id", userId);
        if (comment is not null) request.Content = JsonContent.Create(new { comment });
        return await _client.SendAsync(request);
    }

    private async Task<string?> DecideAsync(string draftId, string action, string userId, string? comment = null)
    {
        var response = await PostDecisionAsync(draftId, action, userId, comment);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Text(await BodyAsync(response), "status");
    }

    private async Task<JsonNode> GetAsync(string url) => JsonNode.Parse(await _client.GetStringAsync(url))!;

    private static async Task<JsonNode> BodyAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    private static string? Text(JsonNode? node, string field) => (string?)node![field];

    private sealed class AdjustableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-10-12T09:30:00-05:00");
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }
}
