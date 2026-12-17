using System.Text.Encodings.Web;
using System.Text.Json;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Duplicates;
using RidgelineQuotes.Api.Quotes;
using RidgelineQuotes.Api.Routing;

namespace RidgelineQuotes.Api.Processing;

/// <summary>One entry of routing_results.json. The order of the properties is the order in the file.</summary>
public sealed record RoutingResult(
    string DraftId,
    string Status,
    decimal? NetTotal,
    decimal? EffectiveDiscountPct,
    string? ApproverId,
    IReadOnlyList<ReviewFlag> SpecialistReviewFlags,
    string? DuplicateOf);

/// <summary>Runs a list of drafts through the same code as POST /quotes and writes where each one goes.</summary>
public static class ProcessCommand
{
    public const string Name = "process";

    /// <summary>The moment the sample drafts must be processed at.</summary>
    public static readonly DateTimeOffset SampleTime = new(2026, 10, 12, 9, 30, 0, TimeSpan.FromHours(-5));

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // Keeps reasons readable; this is not HTML.
        WriteIndented = true
    };

    public static async Task<IReadOnlyList<RoutingResult>> RunAsync(
        IServiceProvider services, IReadOnlyList<DraftQuote> drafts, string outputPath)
    {
        var results = new Dictionary<string, RoutingResult>(StringComparer.Ordinal);

        // In order of arrival, so that the later draft is the duplicate whatever its place in the file.
        foreach (var draft in drafts.OrderBy(draft => draft.CreatedAt))
        {
            var submission = services.GetRequiredService<QuoteSubmission>();
            if (!results.TryAdd(draft.DraftId, ToResult(await submission.SubmitAsync(draft))))
                throw new InvalidDataException($"Draft {draft.DraftId} is more than once in the input.");
        }

        var ordered = drafts.Select(draft => results[draft.DraftId]).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(ordered, Options).ReplaceLineEndings("\n") + "\n");
        return ordered;
    }

    private static RoutingResult ToResult(SubmissionResult submission)
    {
        var quote = submission.Quote;
        return new RoutingResult(
            quote.Draft.DraftId,
            submission.Kind == SubmissionKind.Duplicate ? "duplicate"
                // A quote that could not be priced stays with the specialist too; its flags say why.
                : submission.Requirement == ApprovalRequirement.ApproverRequired ? "approver_required"
                : "specialist_only",
            quote.Totals?.RoundedNet,
            WithoutTrailingZeros(quote.Totals?.RoundedEffectiveDiscountPct),
            quote.ApproverId,
            quote.Flags,
            quote.DuplicateOf);
    }

    /// <summary>17.50 is written as 17.5, as in the specification.</summary>
    private static decimal? WithoutTrailingZeros(decimal? value) => value / 1.0000000000000000000000000000m;
}
