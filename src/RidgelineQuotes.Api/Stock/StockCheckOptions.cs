namespace RidgelineQuotes.Api.Stock;

/// <param name="MaxReadingAge">An older stock reading must be confirmed by a specialist.</param>
public sealed record StockRules(TimeSpan MaxReadingAge);

/// <summary>How hard to try before giving up on the stock API.</summary>
public sealed record StockRetryOptions
{
    public int MaxRetries { get; init; } = 4;
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Time limit for the whole quote. Any wait the API asks for is honored while it fits; a retry that
    /// could only start later is not made and the quote is flagged, so it is never held back for longer.
    /// </summary>
    public TimeSpan MaxTotalTime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Exponential backoff with up to 25% jitter, never shorter than the wait the API asked for.</summary>
    public TimeSpan DelayBefore(int attempt, TimeSpan? retryAfter)
    {
        var backoff = BaseDelay * Math.Pow(2, attempt) * (1 + Random.Shared.NextDouble() / 4);
        return retryAfter > backoff ? retryAfter.Value : backoff;
    }
}
