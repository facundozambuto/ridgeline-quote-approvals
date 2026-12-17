using System.Globalization;
using System.Net;
using Polly;
using Polly.Retry;
using Polly.Timeout;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Stock;

/// <param name="Items">Stock by part number, for the parts the API knows.</param>
public sealed record StockCheck(IReadOnlyDictionary<string, StockItem> Items, IReadOnlyList<ReviewFlag> Flags);

/// <summary>
/// Reads the stock of a quote and flags the lines a specialist must look at. An unavailable stock API
/// never fails the quote: it becomes a flag.
/// </summary>
public sealed class StockCheckService
{
    public const string UnavailableReason = "stock unavailable after retries";

    private readonly StockApiClient _client;
    private readonly StockRules _rules;
    private readonly StockRetryOptions _retry;
    private readonly TimeProvider _clock;
    private readonly ILogger<StockCheckService> _logger;

    public StockCheckService(
        StockApiClient client, StockRules rules, StockRetryOptions retry, TimeProvider clock, ILogger<StockCheckService> logger)
    {
        _client = client;
        _rules = rules;
        _retry = retry;
        _clock = clock;
        _logger = logger;
    }

    public async Task<StockCheck> CheckAsync(DraftQuote draft, CancellationToken cancellationToken = default)
    {
        var items = new Dictionary<string, StockItem>(StringComparer.Ordinal);
        var notFound = new HashSet<string>(StringComparer.Ordinal);
        var unavailable = new HashSet<string>(StringComparer.Ordinal);
        var failures = new HashSet<string>(StringComparer.Ordinal);
        var started = _clock.GetTimestamp();

        // One call per quote; more only when the quote has more parts than the API accepts at once.
        foreach (var parts in draft.Lines.Select(line => line.PartNumber).Distinct().Chunk(StockApiClient.MaxPartsPerRequest))
        {
            var outOfTime = false;
            var pipeline = BuildPipeline(started, () => outOfTime = true);
            try
            {
                var batch = await pipeline.ExecuteAsync(
                    async token => await _client.GetStockAsync(parts, token), cancellationToken);

                foreach (var (part, item) in batch.Items) items[part] = item;
                notFound.UnionWith(batch.NotFound);
            }
            catch (Exception exception) when (exception is StockApiException or HttpRequestException or TimeoutRejectedException)
            {
                _logger.LogWarning(exception, "Stock is unavailable for draft {DraftId}", draft.DraftId);
                unavailable.UnionWith(parts);
                failures.Add(
                    outOfTime ? $"stock unavailable within the {_retry.MaxTotalTime.TotalMinutes:0}-minute limit"
                    : IsTransient(exception) ? UnavailableReason
                    : "stock unavailable, request rejected by the API");
            }
        }

        var flags = failures.Select(reason => new ReviewFlag(null, reason)).ToList();

        var now = _clock.GetUtcNow();
        foreach (var line in draft.Lines.Where(line => !unavailable.Contains(line.PartNumber)))
            flags.AddRange(Review(line.PartNumber).Select(reason => new ReviewFlag(line.Line, reason)));

        return new StockCheck(items, flags);

        IEnumerable<string> Review(string part)
        {
            if (notFound.Contains(part))
            {
                yield return $"part {part} not found in the stock API";
                yield break;
            }

            if (!items.TryGetValue(part, out var item))
            {
                yield return $"part {part} missing from the stock API response";
                yield break;
            }

            if (item.Warehouses.Values.All(quantity => quantity <= 0))
                yield return "out of stock in all warehouses";

            if (now - item.AsOf > _rules.MaxReadingAge)
                yield return string.Create(CultureInfo.InvariantCulture,
                    $"stock reading older than {_rules.MaxReadingAge.TotalHours:0.##} hours");
        }
    }

    /// <param name="started">When the work on this quote began; the time limit covers all of its calls.</param>
    /// <param name="onOutOfTime">Called when a retry is skipped because it would start after the limit.</param>
    private ResiliencePipeline BuildPipeline(long started, Action onOutOfTime) =>
        new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = _retry.MaxRetries,
                ShouldHandle = arguments =>
                {
                    if (!IsTransient(arguments.Outcome.Exception)) return ValueTask.FromResult(false);

                    var isLastAttempt = arguments.AttemptNumber >= _retry.MaxRetries;
                    var wait = Delay(arguments.AttemptNumber, arguments.Outcome.Exception);
                    if (isLastAttempt || _clock.GetElapsedTime(started) + wait <= _retry.MaxTotalTime)
                        return ValueTask.FromResult(true);

                    onOutOfTime();
                    return ValueTask.FromResult(false);
                },
                DelayGenerator = arguments =>
                    ValueTask.FromResult<TimeSpan?>(Delay(arguments.AttemptNumber, arguments.Outcome.Exception)),
                OnRetry = arguments =>
                {
                    _logger.LogInformation("Stock API attempt {Attempt} failed ({Reason}); retrying in {Delay}",
                        arguments.AttemptNumber + 1, arguments.Outcome.Exception?.Message, arguments.RetryDelay);
                    return ValueTask.CompletedTask;
                }
            })
            .AddTimeout(_retry.AttemptTimeout) // Inside the retry, so it applies to each attempt.
            .Build();

    private TimeSpan Delay(int attempt, Exception? exception) =>
        _retry.DelayBefore(attempt, (exception as StockApiException)?.RetryAfter);

    private static bool IsTransient(Exception? exception) => exception switch
    {
        HttpRequestException or TimeoutRejectedException => true,
        StockApiException { StatusCode: null } => true, // Unreadable answer.
        StockApiException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests } => true,
        StockApiException { StatusCode: >= HttpStatusCode.InternalServerError } => true,
        _ => false
    };
}
