namespace RidgelineQuotes.Api.Configuration;

/// <summary>A clock that always returns the same instant. Timers still run in real time.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}

public static class BusinessTime
{
    private static readonly TimeZoneInfo Central = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    /// <summary>Today's date for Ridgeline (US Central), whatever the server's time zone is.</summary>
    public static DateOnly CentralToday(this TimeProvider clock) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Central).DateTime);
}
