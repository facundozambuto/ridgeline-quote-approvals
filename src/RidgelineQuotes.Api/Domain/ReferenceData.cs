namespace RidgelineQuotes.Api.Domain;

public sealed record Product(
    string PartNumber,
    string Description,
    string Category,
    string Unit,
    decimal ListPrice,
    string Status,
    string? ReplacedBy,
    string PrimaryWarehouse);

public sealed record Customer(string CustomerId, string Name, string Region, string PricingTier);

public sealed record ContractPrice(
    string CustomerId,
    string PartNumber,
    decimal Price,
    DateOnly ValidFrom,
    DateOnly ValidTo);

public sealed record Approver(
    string ApproverId,
    string Name,
    string Role,
    string Region,
    string? BackupApproverId,
    DateOnly? OutOfOfficeFrom,
    DateOnly? OutOfOfficeTo);

/// <summary>In-memory, read-only copy of the nightly reporting database export.</summary>
public sealed record ReferenceData(
    IReadOnlyDictionary<string, Product> Products,
    IReadOnlyDictionary<string, Customer> Customers,
    IReadOnlyList<ContractPrice> ContractPrices,
    IReadOnlyDictionary<string, Approver> Approvers,
    DateTimeOffset ExportedAt);
