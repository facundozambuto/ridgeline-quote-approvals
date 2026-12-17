using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Stock;

namespace RidgelineQuotes.Tests;

public class StockCheckTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-12T09:30:00-05:00");
    private static readonly StockRetryOptions Fast = new() { BaseDelay = TimeSpan.FromMilliseconds(1) };

    private const string Unavailable = """{"error":"service_unavailable","retry_after_seconds":0}""";

    [Fact]
    public async Task Flags_the_sample_drafts_with_one_call_each()
    {
        var fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(TestData.Folder, "stock_fixture.json")))!.AsObject();
        var api = new StubApi((parts, _) => Ok(
            parts.Where(fixture.ContainsKey).Select(part => fixture[part]!.ToJsonString()),
            parts.Where(part => !fixture.ContainsKey(part))));
        var service = Service(api);
        var drafts = DraftQuoteLoader.Load(TestData.Folder);

        var flags = new List<(string, int?, string)>();
        foreach (var draft in drafts)
            flags.AddRange((await service.CheckAsync(draft)).Flags.Select(flag => (draft.DraftId, flag.Line, flag.Reason)));

        Assert.Equal(
            [
                ("DQ-24103", 3, "part RL120374 not found in the stock API"),
                ("DQ-24104", 1, "stock reading older than 24 hours"),
                ("DQ-24108", 1, "out of stock in all warehouses"),
                ("DQ-24109", 6, "stock reading older than 24 hours")
            ],
            flags);
        Assert.Equal(drafts.Count, api.Calls);
    }

    [Theory]
    [InlineData("2026-10-11T09:30:00-05:00", false)] // exactly 24 hours
    [InlineData("2026-10-11T09:29:59-05:00", true)]
    public async Task Flags_a_reading_older_than_the_limit(string asOf, bool flagged)
    {
        var check = await Service(new StubApi((_, _) => Ok([Item("P1", 5, asOf)], []))).CheckAsync(Draft("P1"));

        Assert.Equal(flagged ? [new ReviewFlag(1, "stock reading older than 24 hours")] : [], check.Flags);
    }

    [Fact]
    public async Task Stock_in_a_single_warehouse_is_enough()
    {
        const string item = """{"part_number":"P1","warehouses":{"DAL":0,"PHX":1},"as_of":"2026-10-12T08:00:00-05:00"}""";

        Assert.Empty((await Service(new StubApi((_, _) => Ok([item], []))).CheckAsync(Draft("P1"))).Flags);
    }

    [Fact]
    public async Task A_part_the_api_did_not_answer_is_not_reported_as_not_found()
    {
        var check = await Service(new StubApi((_, _) => Ok([Item("P1")], []))).CheckAsync(Draft("P1", "P2"));

        Assert.Equal([new ReviewFlag(2, "part P2 missing from the stock API response")], check.Flags);
    }

    [Fact]
    public async Task Recovers_when_a_retry_succeeds()
    {
        var api = new StubApi((_, call) => call < 5 ? (HttpStatusCode.ServiceUnavailable, Unavailable) : Ok([Item("P1")], []));

        var check = await Service(api).CheckAsync(Draft("P1"));

        Assert.Equal(5, api.Calls);
        Assert.Empty(check.Flags);
        Assert.Contains("P1", check.Items.Keys);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, Unavailable, 5, "stock unavailable after retries")]
    [InlineData(HttpStatusCode.OK, "not json", 5, "stock unavailable after retries")]
    [InlineData(HttpStatusCode.BadRequest, "{}", 1, "stock unavailable, request rejected by the API")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"retry_after_seconds":301}""", 1, "stock unavailable within the 5-minute limit")]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"retry_after_seconds":1e30}""", 1, "stock unavailable within the 5-minute limit")]
    public async Task Flags_the_quote_once_when_stock_is_unavailable(HttpStatusCode status, string body, int calls, string reason)
    {
        var api = new StubApi((_, _) => (status, body));

        var check = await Service(api).CheckAsync(Draft("P1", "P2"));

        Assert.Equal([new ReviewFlag(null, reason)], check.Flags);
        Assert.Empty(check.Items);
        Assert.Equal(calls, api.Calls);
    }

    [Fact]
    public async Task Retries_network_errors()
    {
        var api = new StubApi((_, _) => throw new HttpRequestException("connection refused"));

        var check = await Service(api).CheckAsync(Draft("P1"));

        Assert.Equal([new ReviewFlag(null, "stock unavailable after retries")], check.Flags);
        Assert.Equal(5, api.Calls);
    }

    [Fact]
    public async Task Gives_up_on_an_api_that_hangs()
    {
        var api = new StubApi((_, _) => Ok([Item("P1")], []), hang: true);
        var service = Service(api, Fast with { MaxRetries = 1, AttemptTimeout = TimeSpan.FromMilliseconds(50) });

        var check = await service.CheckAsync(Draft("P1")).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([new ReviewFlag(null, "stock unavailable after retries")], check.Flags);
        Assert.Equal(2, api.Calls);
    }

    [Fact]
    public async Task A_cancelled_request_is_not_reported_as_unavailable_stock()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var service = Service(new StubApi((_, _) => Ok([], []), hang: true));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckAsync(Draft("P1"), cancellation.Token));
    }

    [Fact]
    public async Task Waits_as_long_as_the_api_asks()
    {
        var api = new StubApi((_, call) => call == 1
            ? (HttpStatusCode.ServiceUnavailable, """{"retry_after_seconds":0.5}""")
            : Ok([Item("P1")], []));
        var watch = Stopwatch.StartNew();

        await Service(api).CheckAsync(Draft("P1"));

        Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(450), $"Waited only {watch.Elapsed}.");
    }

    [Theory]
    [InlineData(11)]
    [InlineData(120)]
    [InlineData(290)]
    public async Task Keeps_waiting_when_the_api_asks_for_a_long_but_acceptable_pause(int seconds)
    {
        var api = new StubApi((_, _) => (HttpStatusCode.ServiceUnavailable, $$"""{"retry_after_seconds":{{seconds}}}"""));

        var check = Service(api, new StockRetryOptions()).CheckAsync(Draft("P1"));

        // Giving up would complete the check at once.
        await Assert.ThrowsAsync<TimeoutException>(() => check.WaitAsync(TimeSpan.FromMilliseconds(300)));
        Assert.Equal(1, api.Calls);
    }

    [Fact]
    public async Task The_time_limit_covers_all_the_waits_of_a_quote()
    {
        // Each wait fits on its own, but the second one would end after the limit.
        var api = new StubApi((_, _) => (HttpStatusCode.ServiceUnavailable, """{"retry_after_seconds":0.6}"""));
        var service = Service(api, Fast with { MaxTotalTime = TimeSpan.FromSeconds(1) });

        var check = await service.CheckAsync(Draft("P1"));

        Assert.Equal(2, api.Calls);
        Assert.StartsWith("stock unavailable within the", Assert.Single(check.Flags).Reason);
    }

    [Fact]
    public void Backs_off_exponentially_but_never_less_than_requested()
    {
        var options = new StockRetryOptions { BaseDelay = TimeSpan.FromSeconds(1) };

        Assert.InRange(options.DelayBefore(0, null).TotalSeconds, 1, 1.25);
        Assert.InRange(options.DelayBefore(3, null).TotalSeconds, 8, 10);
        Assert.InRange(options.DelayBefore(3, TimeSpan.FromSeconds(2)).TotalSeconds, 8, 10);
        Assert.Equal(2, options.DelayBefore(0, TimeSpan.FromSeconds(2)).TotalSeconds);
    }

    [Fact]
    public async Task Splits_large_quotes_and_keeps_the_part_that_worked()
    {
        var api = new StubApi((parts, _) => parts.Contains("P51")
            ? (HttpStatusCode.ServiceUnavailable, Unavailable)
            : Ok(parts.Where(part => part != "P7").Select(part => Item(part)), ["P7"]));

        var check = await Service(api).CheckAsync(Draft(Enumerable.Range(1, 60).Select(number => $"P{number}").ToArray()));

        Assert.Equal(
            [new ReviewFlag(null, "stock unavailable after retries"), new ReviewFlag(7, "part P7 not found in the stock API")],
            check.Flags);
        Assert.Equal(49, check.Items.Count);
        Assert.Equal(6, api.Calls);
    }

    [Fact]
    public void The_app_provides_the_stock_check_with_the_24_hour_limit()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var scope = factory.Services.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetService<StockCheckService>());
        Assert.Equal(new StockRules(TimeSpan.FromHours(24)), scope.ServiceProvider.GetService<StockRules>());
    }

    private static StockCheckService Service(HttpMessageHandler api, StockRetryOptions? retry = null) => new(
        new StockApiClient(new HttpClient(api) { BaseAddress = new Uri("http://stock.test/") }),
        new StockRules(TimeSpan.FromHours(24)), retry ?? Fast, new FixedTimeProvider(Now), NullLogger<StockCheckService>.Instance);

    private static DraftQuote Draft(params string[] parts) => new()
    {
        DraftId = "DQ-1", RfqId = "RFQ-1", CustomerId = "C1", CreatedAt = Now, PreparedBy = "S01", ProposedDiscountPct = 0,
        Lines = parts.Select((part, index) => new DraftLine
        {
            Line = index + 1, PartNumber = part, Description = "Test part", Quantity = 1, Unit = "EA", ExtractionConfidence = 1
        }).ToList()
    };

    private static string Item(string part, int quantity = 5, string asOf = "2026-10-12T08:00:00-05:00") =>
        $$"""{"part_number":"{{part}}","warehouses":{"DAL":{{quantity}}},"as_of":"{{asOf}}"}""";

    private static (HttpStatusCode, string) Ok(IEnumerable<string> items, IEnumerable<string> notFound) =>
        (HttpStatusCode.OK, $$"""{"items":[{{string.Join(',', items)}}],"not_found":[{{string.Join(',', notFound.Select(part => $"\"{part}\""))}}]}""");

    /// <summary>Answers with the requested parts and the number of the call, starting at 1.</summary>
    private sealed class StubApi(Func<string[], int, (HttpStatusCode Status, string Body)> answer, bool hang = false) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (hang) await Task.Delay(Timeout.Infinite, cancellationToken);

            var (status, body) = answer(request.RequestUri!.Query.Split('=')[1].Split(','), Calls);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }
}
