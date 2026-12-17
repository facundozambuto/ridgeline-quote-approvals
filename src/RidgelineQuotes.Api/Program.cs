using RidgelineQuotes.Api.Configuration;
using RidgelineQuotes.Api.Data;
using RidgelineQuotes.Api.Stock;

var root = RepositoryRoot.Find();
if (root is not null) DotEnv.Load(Path.Combine(root, ".env"));

var settings = AppSettings.Read(Environment.GetEnvironmentVariable, root);

// Without ASPNETCORE_URLS, ASP.NET Core listens on http://localhost:5000.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(settings);
builder.Services.AddSingleton(settings.FixedNow is { } now ? new FixedTimeProvider(now) : TimeProvider.System);
builder.Services.AddSingleton(ReferenceDataLoader.Load(settings.DataDirectory));
builder.Services.AddHttpClient<StockApiClient>(client => client.BaseAddress = settings.StockApiUrl);

var app = builder.Build();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
