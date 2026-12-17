using Microsoft.AspNetCore.Mvc.Testing;

namespace RidgelineQuotes.Tests;

public class HealthEndpointTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Health_is_ok() =>
        Assert.Equal("""{"status":"ok"}""", await factory.CreateClient().GetStringAsync("/health"));
}
