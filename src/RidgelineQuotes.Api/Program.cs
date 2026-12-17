using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Stock;

var root = RepositoryRoot.Find();
if (root is not null) DotEnv.Load(Path.Combine(root, ".env"));

var settings = AppSettings.Read(Environment.GetEnvironmentVariable, root);

// Without ASPNETCORE_URLS, ASP.NET Core listens on http://localhost:5000.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(settings.FixedNow is { } now ? new FixedTimeProvider(now) : TimeProvider.System);
builder.Services.AddSingleton(ReferenceDataLoader.Load(settings.DataDirectory));
// Step 4 replaces these two values with the ones in rules/approval_rules.json.
builder.Services.AddSingleton(new PricingRules(ExportMaxAge: TimeSpan.FromHours(36)));
builder.Services.AddSingleton(new StockRules(MaxReadingAge: TimeSpan.FromHours(24)));
builder.Services.AddSingleton(new StockRetryOptions());
builder.Services.AddSingleton<PricingService>();
builder.Services.AddHttpClient<StockApiClient>(client => client.BaseAddress = settings.StockApiUrl);
builder.Services.AddTransient<StockCheckService>();

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
