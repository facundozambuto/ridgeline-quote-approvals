using System.Text.Json;
using Microsoft.Data.Sqlite;
using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Duplicates;
using RidgelineQuotes.Api.Endpoints;
using RidgelineQuotes.Api.Persistence;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Processing;
using RidgelineQuotes.Api.Quotes;
using RidgelineQuotes.Api.Routing;
using RidgelineQuotes.Api.Rules;
using RidgelineQuotes.Api.Stock;

var root = RepositoryRoot.Find();
if (root is not null) DotEnv.Load(Path.Combine(root, ".env"));

var settings = AppSettings.Read(Environment.GetEnvironmentVariable, root);

var isProcess = args.FirstOrDefault() == ProcessCommand.Name;
string? temporaryFolder = null;
if (isProcess)
{
    // A new database each time: with the previous run still stored, every draft would be a retry.
    temporaryFolder = Directory.CreateTempSubdirectory("ridgeline-process-").FullName;
    settings = settings with
    {
        DatabasePath = Path.Combine(temporaryFolder, "quotes.db"),
        FixedNow = settings.FixedNow ?? ProcessCommand.SampleTime
    };
}

var rules = ApprovalRules.Load(settings.RulesPath);

// Without ASPNETCORE_URLS, ASP.NET Core listens on http://localhost:5000.
var builder = WebApplication.CreateBuilder(args);

builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning); // Retries are already logged by StockCheckService.

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(settings.FixedNow is { } now ? new FixedTimeProvider(now) : TimeProvider.System);
builder.Services.AddSingleton(ReferenceDataLoader.Load(settings.DataDirectory));
builder.Services.AddSingleton(rules);
builder.Services.AddSingleton(new PricingRules(ExportMaxAge: TimeSpan.FromHours(rules.ExportMaxAgeHours)));
builder.Services.AddSingleton(new StockRules(MaxReadingAge: TimeSpan.FromHours(rules.StockMaxAgeHours)));
builder.Services.AddSingleton(new StockRetryOptions());
builder.Services.AddSingleton<PricingService>();
builder.Services.AddSingleton<ApprovalRouter>();
builder.Services.AddSingleton<DuplicateDetector>();
builder.Services.AddSingleton(new QuoteDatabase(settings.DatabasePath));
builder.Services.AddSingleton<QuoteWorkflow>();
builder.Services.AddHttpClient<StockApiClient>(client => client.BaseAddress = settings.StockApiUrl);
builder.Services.AddTransient<StockCheckService>();
builder.Services.AddTransient<QuoteEvaluator>();
builder.Services.AddTransient<QuoteSubmission>();
builder.Services.AddProblemDetails();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false); // Plain 400, also in development.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.PropertyNameCaseInsensitive = false;
});

var app = builder.Build();

if (isProcess)
{
    try
    {
        var output = Path.Combine(root ?? Directory.GetCurrentDirectory(), "outputs", "routing_results.json");
        var results = await ProcessCommand.RunAsync(app.Services, DraftQuoteLoader.Load(settings.DataDirectory), output);
        foreach (var result in results)
            Console.WriteLine($"{result.DraftId}  {result.Status,-17}  {result.ApproverId ?? "-",-3}  {result.SpecialistReviewFlags.Count} flag(s)");
        Console.WriteLine($"Wrote {results.Count} results to {output}");
    }
    finally
    {
        await app.DisposeAsync();
        SqliteConnection.ClearAllPools(); // Releases the file so it can be deleted.
        Directory.Delete(temporaryFolder!, recursive: true);
    }
    return;
}

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapQuoteEndpoints();

app.Run();

public partial class Program;
