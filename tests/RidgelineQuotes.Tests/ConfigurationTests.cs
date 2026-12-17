using RidgelineQuotes.Api.Configuration;

namespace RidgelineQuotes.Tests;

public class ConfigurationTests
{
    private static AppSettings Read(params (string Name, string Value)[] variables) =>
        AppSettings.Read(
            name => variables.FirstOrDefault(variable => variable.Name == name).Value,
            Path.GetTempPath());

    [Fact]
    public void Uses_defaults_when_nothing_is_set()
    {
        var settings = Read(("APP_FIXED_NOW", ""));

        Assert.Equal("http://127.0.0.1:8080/", settings.StockApiUrl.AbsoluteUri);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "data"), settings.DataDirectory);
        Assert.Equal(Path.Combine(Path.GetTempPath(), "rules", "approval_rules.json"), settings.RulesPath);
        Assert.Null(settings.FixedNow);
    }

    [Fact]
    public void Reads_the_stock_url_and_the_fixed_clock()
    {
        var settings = Read(
            ("STOCK_API_URL", "https://stock.example/base"),
            ("APP_FIXED_NOW", "2026-10-12T09:30:00-05:00"));

        Assert.Equal("https://stock.example/base/", settings.StockApiUrl.AbsoluteUri);
        Assert.Equal(new DateTimeOffset(2026, 10, 12, 9, 30, 0, TimeSpan.FromHours(-5)), settings.FixedNow);
    }

    [Theory]
    [InlineData("STOCK_API_URL", "localhost:8080")]
    [InlineData("APP_FIXED_NOW", "2026-10-12T09:30:00")]
    public void Rejects_invalid_values(string name, string value)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Read((name, value)));
        Assert.Contains(name, error.Message);
    }

    [Fact]
    public void Parses_env_files()
    {
        var values = DotEnv.Parse(["# comment", "", "A=1", " B = \"two words\" ", "C='x=y'", "D=", "E=\"", "broken"]);

        Assert.Equal(
            new Dictionary<string, string> { ["A"] = "1", ["B"] = "two words", ["C"] = "x=y", ["D"] = "", ["E"] = "\"" },
            values);
    }

    [Fact]
    public void Real_environment_variables_win_over_the_env_file()
    {
        const string existing = "RIDGELINE_TEST_EXISTING", added = "RIDGELINE_TEST_ADDED";
        var file = Path.GetTempFileName();
        try
        {
            Environment.SetEnvironmentVariable(existing, "real");
            File.WriteAllText(file, $"{existing}=file\n{added}=file\n");

            DotEnv.Load(file);

            Assert.Equal("real", Environment.GetEnvironmentVariable(existing));
            Assert.Equal("file", Environment.GetEnvironmentVariable(added));
        }
        finally
        {
            Environment.SetEnvironmentVariable(existing, null);
            Environment.SetEnvironmentVariable(added, null);
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("2026-10-12T09:30:00-05:00", 12)]
    [InlineData("2026-10-13T04:59:00+00:00", 12)] // 23:59 Central on the 12th
    [InlineData("2026-10-13T05:00:00+00:00", 13)]
    public void Today_is_the_central_date(string now, int day)
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse(now));

        Assert.Equal(DateTimeOffset.Parse(now), clock.GetUtcNow());
        Assert.Equal(new DateOnly(2026, 10, day), clock.CentralToday());
    }
}
