using RidgelineQuotes.Api.Configuration;

namespace RidgelineQuotes.Tests;

internal static class TestData
{
    private static readonly string Root =
        RepositoryRoot.Find() ?? throw new InvalidOperationException("Repository root not found.");

    public static string Folder { get; } = Path.Combine(Root, "data");
    public static string RulesPath { get; } = Path.Combine(Root, "rules", "approval_rules.json");
}
