using System.Globalization;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Pricing;

public static class ExportAgeCheck
{
    /// <summary>Returns a flag when the reporting export is older than the limit set by the approval policy.</summary>
    public static ReviewFlag? Check(DateTimeOffset exportedAt, DateTimeOffset now, TimeSpan maxAge) =>
        now - exportedAt > maxAge
            ? new ReviewFlag(null, string.Create(CultureInfo.InvariantCulture,
                $"reporting export older than {maxAge.TotalHours:0.##} hours"))
            : null;
}
