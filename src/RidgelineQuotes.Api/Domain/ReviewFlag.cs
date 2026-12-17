namespace RidgelineQuotes.Api.Domain;

/// <summary>Something a quote specialist must look at. Line is null when it concerns the whole quote.</summary>
public sealed record ReviewFlag(int? Line, string Reason);
