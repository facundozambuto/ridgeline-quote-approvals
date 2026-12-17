using System.Globalization;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Rules;

namespace RidgelineQuotes.Api.Extraction;

public static class ExtractionCheck
{
    /// <summary>Flags the lines the extraction service was not sure about.</summary>
    public static IReadOnlyList<ReviewFlag> Check(DraftQuote draft, ApprovalRules rules) =>
        draft.Lines
            .Where(line => line.ExtractionConfidence < rules.MinExtractionConfidence)
            .Select(line => new ReviewFlag(line.Line, string.Create(CultureInfo.InvariantCulture,
                $"extraction confidence {line.ExtractionConfidence:0.00##}")))
            .ToList();
}
