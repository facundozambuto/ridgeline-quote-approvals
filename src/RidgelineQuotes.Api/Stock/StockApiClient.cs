using System.Text.Json;

namespace RidgelineQuotes.Api.Stock;

/// <summary>Typed client for the read-only stock API. It makes a single attempt per call.</summary>
public sealed class StockApiClient(HttpClient http)
{
    public const int MaxPartsPerRequest = 50;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    public async Task<StockBatch> GetStockAsync(
        IEnumerable<string> partNumbers, CancellationToken cancellationToken = default)
    {
        var parts = partNumbers.Distinct(StringComparer.Ordinal).ToArray();

        if (parts.Length == 0)
            return new StockBatch(new Dictionary<string, StockItem>(), new HashSet<string>());

        // The API accepts at most 50 parts, so refuse instead of silently losing lines.
        if (parts.Length > MaxPartsPerRequest)
            throw new ArgumentException($"At most {MaxPartsPerRequest} parts per request.", nameof(partNumbers));

        var query = string.Join(',', parts.Select(Uri.EscapeDataString));
        using var response = await http.GetAsync($"v1/stock?part_numbers={query}", cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new StockApiException(
                $"The stock API returned {(int)response.StatusCode}.", response.StatusCode, ReadRetryAfter(body));

        return ParseBatch(body);
    }

    private static StockBatch ParseBatch(string body)
    {
        try
        {
            var batch = JsonSerializer.Deserialize<BatchResponse>(body, Options);
            if (batch?.Items is null || batch.NotFound is null
                || batch.Items.Any(item => item?.PartNumber is null || item.Warehouses is null))
                throw new StockApiException("The stock API returned an incomplete response.");

            return new StockBatch(
                batch.Items.ToDictionary(item => item.PartNumber, StringComparer.Ordinal),
                batch.NotFound.ToHashSet(StringComparer.Ordinal));
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new StockApiException("The stock API returned an unreadable response.", innerException: exception);
        }
    }

    private static TimeSpan? ReadRetryAfter(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("retry_after_seconds", out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var seconds)
                && seconds >= 0
                    ? TimeSpan.FromSeconds(Math.Min(seconds, 86_400)) // One day: avoids an overflow, still far too long to wait.
                    : null;
        }
        catch (JsonException)
        {
            return null; // Error pages from a proxy are not JSON.
        }
    }

    private sealed record BatchResponse
    {
        public required IReadOnlyList<StockItem> Items { get; init; }
        public required IReadOnlyList<string> NotFound { get; init; }
    }
}
