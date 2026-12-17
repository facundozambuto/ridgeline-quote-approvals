using System.Net;
using RidgelineQuotes.Api.Stock;

namespace RidgelineQuotes.Tests;

public class StockApiClientTests
{
    private const string Batch = """
        {"items":[{"part_number":"RL171482","warehouses":{"DAL":101,"PHX":91,"ATL":0},"as_of":"2026-10-12T08:00:00-05:00"}],
         "not_found":["RL120374"]}
        """;

    [Fact]
    public async Task Reads_a_batch_with_one_request_for_distinct_parts()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, Batch);

        var stock = await Client(handler).GetStockAsync(["RL171482", "RL120374", "RL171482"]);

        Assert.Equal("http://stock.test/v1/stock?part_numbers=RL171482,RL120374", Assert.Single(handler.Requests));
        var item = Assert.Single(stock.Items).Value;
        Assert.Equal(101, item.Warehouses["DAL"]);
        Assert.Equal(DateTimeOffset.Parse("2026-10-12T08:00:00-05:00"), item.AsOf);
        Assert.Equal("RL120374", Assert.Single(stock.NotFound));
    }

    [Theory]
    [InlineData("""{"error":"service_unavailable","retry_after_seconds":2}""", 2)]
    [InlineData("<html>Bad gateway</html>", null)]
    [InlineData("""{"retry_after_seconds":"soon"}""", null)]
    public async Task Reports_503_with_the_requested_wait(string body, int? seconds)
    {
        var client = Client(new FakeHandler(HttpStatusCode.ServiceUnavailable, body));

        var error = await Assert.ThrowsAsync<StockApiException>(() => client.GetStockAsync(["RL171482"]));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Equal(seconds, (int?)error.RetryAfter?.TotalSeconds);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"items":null,"not_found":[]}""")]
    [InlineData("""{"items":[null],"not_found":[]}""")]
    public async Task Reports_an_unreadable_answer(string body)
    {
        var client = Client(new FakeHandler(HttpStatusCode.OK, body));

        await Assert.ThrowsAsync<StockApiException>(() => client.GetStockAsync(["RL171482"]));
    }

    [Fact]
    public async Task Makes_no_request_for_zero_or_too_many_parts()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, Batch);
        var client = Client(handler);

        Assert.Empty((await client.GetStockAsync([])).Items);
        await Assert.ThrowsAsync<ArgumentException>(
            () => client.GetStockAsync(Enumerable.Range(0, 51).Select(number => $"P{number}")));

        Assert.Empty(handler.Requests);
    }

    private static StockApiClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://stock.test/") });

    private sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
