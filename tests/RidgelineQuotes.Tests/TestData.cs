using RidgelineQuotes.Api.Configuration;

namespace RidgelineQuotes.Tests;

internal static class TestData
{
    public static string Folder { get; } = Path.Combine(
        RepositoryRoot.Find() ?? throw new InvalidOperationException("Repository root not found."), "data");
}
