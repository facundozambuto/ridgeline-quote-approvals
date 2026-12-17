namespace RidgelineQuotes.Api.Configuration;

/// <summary>Minimal .env reader: KEY=VALUE lines, # comment lines, optional matching quotes.</summary>
public static class DotEnv
{
    /// <summary>Loads the file if it exists. Variables already set in the environment win.</summary>
    public static void Load(string path)
    {
        if (!File.Exists(path)) return;

        foreach (var (key, value) in Parse(File.ReadLines(path)))
        {
            if (Environment.GetEnvironmentVariable(key) is null)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    public static IReadOnlyDictionary<string, string> Parse(IEnumerable<string> lines)
    {
        var values = new Dictionary<string, string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            var separator = line.IndexOf('=');
            if (line.StartsWith('#') || separator <= 0) continue;

            var value = line[(separator + 1)..].Trim();
            if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
                value = value[1..^1];

            values[line[..separator].Trim()] = value;
        }
        return values;
    }
}
