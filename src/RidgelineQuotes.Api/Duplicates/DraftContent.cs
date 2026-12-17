using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Duplicates;

public static class DraftContent
{
    /// <summary>Same parts, quantities and units, in any order. Descriptions and line numbers do not count.</summary>
    public static bool SameLines(DraftQuote first, DraftQuote second) => Keys(first).SequenceEqual(Keys(second));

    /// <summary>
    /// Identifies what a draft says, to tell a retry from a changed draft with the same draft_id.
    /// Leaves out created_at and note, which a resubmission may change without changing the quote.
    /// </summary>
    public static string Fingerprint(DraftQuote draft)
    {
        var content = JsonSerializer.Serialize(new object[]
        {
            draft.DraftId, draft.RfqId, draft.CustomerId, draft.PreparedBy, Number(draft.ProposedDiscountPct),
            draft.Lines.Select(line => new object[]
            {
                line.Line, line.PartNumber, line.Description, line.Quantity, line.Unit, Number(line.ExtractionConfidence)
            })
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    }

    private static IEnumerable<(string Part, int Quantity, string Unit)> Keys(DraftQuote draft) =>
        draft.Lines
            .Select(line => (line.PartNumber.Trim().ToUpperInvariant(), line.Quantity, line.Unit.Trim().ToUpperInvariant()))
            .Order();

    /// <summary>Writes 8 and 8.0 the same way.</summary>
    private static string Number(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);
}
