using System.Net;

namespace RidgelineQuotes.Api.Stock;

public sealed record StockItem
{
    public required string PartNumber { get; init; }
    public required IReadOnlyDictionary<string, int> Warehouses { get; init; }
    public required DateTimeOffset AsOf { get; init; }
}

/// <summary>
/// A part that is in neither collection was not answered by the API. That is different from
/// "not found" and must not be reported as such.
/// </summary>
public sealed record StockBatch(IReadOnlyDictionary<string, StockItem> Items, IReadOnlySet<string> NotFound);

/// <summary>The stock API answered with an error or with something that could not be read.</summary>
public sealed class StockApiException(
    string message,
    HttpStatusCode? statusCode = null,
    TimeSpan? retryAfter = null,
    Exception? innerException = null) : Exception(message, innerException)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;

    /// <summary>Wait requested by the API (retry_after_seconds in the response body).</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
