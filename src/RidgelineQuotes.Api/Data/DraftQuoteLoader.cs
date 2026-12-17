using System.Text.Json;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Data;

public static class DraftQuoteLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>Reads draft_quotes.json, keeping the order of the file.</summary>
    public static IReadOnlyList<DraftQuote> Load(string dataDirectory) =>
        Parse(File.ReadAllText(Path.Combine(dataDirectory, "draft_quotes.json")));

    public static IReadOnlyList<DraftQuote> Parse(string json) =>
        JsonSerializer.Deserialize<DraftFile>(json, Options)?.Drafts
        ?? throw new InvalidDataException("draft_quotes.json has no drafts.");

    private sealed record DraftFile
    {
        public required IReadOnlyList<DraftQuote> Drafts { get; init; }
    }
}
