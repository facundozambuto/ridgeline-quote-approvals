using System.Globalization;
using System.Text.Json;
using CsvHelper;
using RidgelineQuotes.Api.Domain;

namespace RidgelineQuotes.Api.Data;

/// <summary>
/// Reads the nightly reporting export. Files are only ever opened for reading, and a malformed row
/// stops the load: a wrong price must not reach a quote unnoticed.
/// </summary>
public static class ReferenceDataLoader
{
    public static ReferenceData Load(string dataDirectory)
    {
        var folder = Path.Combine(dataDirectory, "reporting_db");

        var products = ReadCsv(Path.Combine(folder, "products.csv"), row => new Product(
            row.Text("part_number"),
            row.Text("description"),
            row.Text("category"),
            row.Text("unit"),
            row.Price("list_price"),
            row.Text("status"),
            row.OptionalText("replaced_by"),
            row.Text("primary_warehouse")));

        var customers = ReadCsv(Path.Combine(folder, "customers.csv"), row => new Customer(
            row.Text("customer_id"),
            row.Text("name"),
            row.Text("region"),
            row.Text("pricing_tier")));

        var contractPrices = ReadCsv(Path.Combine(folder, "contract_prices.csv"), row => new ContractPrice(
            row.Text("customer_id"),
            row.Text("part_number"),
            row.Price("contract_price"),
            row.Date("valid_from"),
            row.Date("valid_to")));

        var approvers = ReadCsv(Path.Combine(folder, "approvers.csv"), row => new Approver(
            row.Text("approver_id"),
            row.Text("name"),
            row.Text("role"),
            row.Text("region"),
            row.OptionalText("backup_approver_id"),
            row.OptionalDate("out_of_office_from"),
            row.OptionalDate("out_of_office_to")));

        return new ReferenceData(
            Index(products, product => product.PartNumber, "products.csv"),
            Index(customers, customer => customer.CustomerId, "customers.csv"),
            contractPrices,
            Index(approvers, approver => approver.ApproverId, "approvers.csv"),
            ReadExportedAt(Path.Combine(folder, "export_metadata.json")));
    }

    private static List<T> ReadCsv<T>(string path, Func<CsvRow, T> map)
    {
        using var reader = new StreamReader(path);
        using var csv = new CsvReader(reader, CultureInfo.InvariantCulture);

        if (!csv.Read() || !csv.ReadHeader())
            throw new InvalidDataException($"{Path.GetFileName(path)} is empty.");

        var rows = new List<T>();
        while (csv.Read())
            rows.Add(map(new CsvRow(csv, Path.GetFileName(path))));
        return rows;
    }

    private static Dictionary<string, T> Index<T>(List<T> rows, Func<T, string> key, string file)
    {
        var index = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!index.TryAdd(key(row), row))
                throw new InvalidDataException($"{file} has more than one row for '{key(row)}'.");
        }
        return index;
    }

    private static DateTimeOffset ReadExportedAt(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("exported_at").GetDateTimeOffset();
    }

    private readonly struct CsvRow(CsvReader csv, string file)
    {
        public string Text(string column) =>
            OptionalText(column) ?? throw Invalid(column, "is required");

        public string? OptionalText(string column)
        {
            if (!csv.TryGetField<string>(column, out var value))
                throw Invalid(column, "is missing");
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        public decimal Price(string column) =>
            decimal.TryParse(Text(column), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw Invalid(column, "is not a valid price");

        public DateOnly Date(string column) =>
            OptionalDate(column) ?? throw Invalid(column, "is required");

        public DateOnly? OptionalDate(string column)
        {
            if (OptionalText(column) is not { } text) return null;
            return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
                ? value
                : throw Invalid(column, "is not a yyyy-MM-dd date");
        }

        private InvalidDataException Invalid(string column, string problem) =>
            new($"{file}, row {csv.Parser.Row}: {column} {problem}.");
    }
}
