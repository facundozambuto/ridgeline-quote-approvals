using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace RidgelineQuotes.Tests;

/// <summary>Answers like the mock stock API, from the same fixture but without failures or delays.</summary>
internal sealed class SampleStockApi : HttpMessageHandler
{
    private readonly Dictionary<string, JsonElement> _items = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
        File.ReadAllText(Path.Combine(TestData.Folder, "stock_fixture.json")))!;
    private int _calls;

    public int Calls => _calls;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        var parts = request.RequestUri!.Query.Split('=')[1].Split(',');
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new
            {
                items = parts.Where(_items.ContainsKey).Select(part => _items[part]),
                not_found = parts.Where(part => !_items.ContainsKey(part))
            })
        });
    }
}
