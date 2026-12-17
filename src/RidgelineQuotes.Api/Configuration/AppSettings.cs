using System.Globalization;

namespace RidgelineQuotes.Api.Configuration;

public sealed record AppSettings(Uri StockApiUrl, string DataDirectory, string RulesPath, string DatabasePath, DateTimeOffset? FixedNow)
{
    // Not "localhost": Windows tries IPv6 first, which costs 2 s per call when the API is IPv4 only.
    public const string DefaultStockApiUrl = "http://127.0.0.1:8080";

    private static readonly string[] TimestampFormats =
        ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss'Z'"];

    /// <param name="read">Returns the value of an environment variable, or null.</param>
    /// <param name="repositoryRoot">Used for the default locations and for relative paths.</param>
    public static AppSettings Read(Func<string, string?> read, string? repositoryRoot)
    {
        return new AppSettings(
            ParseUrl(Value("STOCK_API_URL") ?? DefaultStockApiUrl),
            ResolvePath("DATA_DIR", "data"),
            ResolvePath("RULES_PATH", Path.Combine("rules", "approval_rules.json")),
            ResolvePath("DB_PATH", "quotes.db"),
            Value("APP_FIXED_NOW") is { } now ? ParseTimestamp(now) : null);

        string? Value(string name) =>
            read(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        string ResolvePath(string name, string defaultPath)
        {
            if (Value(name) is null && repositoryRoot is null)
                throw new InvalidOperationException($"The repository folder was not found. Set {name}.");

            return Path.GetFullPath(Value(name) ?? defaultPath, repositoryRoot ?? Directory.GetCurrentDirectory());
        }
    }

    private static Uri ParseUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("STOCK_API_URL must be an absolute http(s) URL.");

        // Without the trailing slash, HttpClient would drop the last path segment of the base URL.
        return url.AbsoluteUri.EndsWith('/') ? url : new Uri(url.AbsoluteUri + "/");
    }

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.TryParseExact(value, TimestampFormats, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var timestamp)
            ? timestamp
            : throw new InvalidOperationException(
                "APP_FIXED_NOW must look like 2026-10-12T09:30:00-05:00 (the offset is required).");
}
