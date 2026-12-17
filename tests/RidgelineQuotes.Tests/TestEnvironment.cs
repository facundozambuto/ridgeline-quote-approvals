using System.Runtime.CompilerServices;

namespace RidgelineQuotes.Tests;

internal static class TestEnvironment
{
    /// <summary>Keeps tests that start the app away from the developer's database, stock API and clock.</summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        var folder = Directory.CreateTempSubdirectory("ridgeline-tests-").FullName;
        Environment.SetEnvironmentVariable("DB_PATH", Path.Combine(folder, "quotes.db"));
        Environment.SetEnvironmentVariable("STOCK_API_URL", "http://127.0.0.1:1");
        Environment.SetEnvironmentVariable("APP_FIXED_NOW", "2026-10-12T09:30:00-05:00");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temporary folder is harmless.
            }
        };
    }
}
