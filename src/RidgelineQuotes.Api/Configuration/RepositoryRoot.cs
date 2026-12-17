namespace RidgelineQuotes.Api.Configuration;

public static class RepositoryRoot
{
    /// <summary>
    /// Walks up from the working directory, then from the binaries, to the folder that contains
    /// data/reporting_db, so the service starts the same way from any folder. Null if there is none.
    /// </summary>
    public static string? Find() =>
        FindFrom(Directory.GetCurrentDirectory()) ?? FindFrom(AppContext.BaseDirectory);

    private static string? FindFrom(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "data", "reporting_db")))
                return directory.FullName;
        }
        return null;
    }
}
