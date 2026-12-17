using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RidgelineQuotes.Api.Domain;
using RidgelineQuotes.Api.Duplicates;
using RidgelineQuotes.Api.Pricing;
using RidgelineQuotes.Api.Quotes;

namespace RidgelineQuotes.Api.Persistence;

/// <summary>One database transaction. Everything is undone unless Commit is called.</summary>
public sealed class QuoteSession : IDisposable
{
    private const string QuoteColumns =
        "draft, status, priced_lines, flags, net_total, list_total, approver_id, duplicate_of, updated_at";

    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;

    internal QuoteSession(SqliteConnection connection, bool write)
    {
        _connection = connection;
        _transaction = connection.BeginTransaction(deferred: !write);
    }

    public void Commit() => _transaction.Commit();

    public void Dispose()
    {
        _transaction.Dispose();
        _connection.Dispose();
    }

    public Quote? Get(string draftId) =>
        Query($"SELECT {QuoteColumns} FROM quotes WHERE draft_id = $id", ReadQuote, ("$id", draftId)).SingleOrDefault();

    /// <param name="status">Null for every quote.</param>
    public IReadOnlyList<Quote> List(QuoteStatus? status) =>
        Query($"SELECT {QuoteColumns} FROM quotes WHERE $status IS NULL OR status = $status ORDER BY draft_id",
            ReadQuote, ("$status", status?.Name()));

    /// <summary>The stored drafts that matter to decide whether a draft is new.</summary>
    public IReadOnlyList<ReceivedDraft> GetReceived(string draftId, string rfqId) =>
        Query("SELECT draft, duplicate_of FROM quotes WHERE draft_id = $id OR rfq_id = $rfq",
            row => new ReceivedDraft(FromJson<DraftQuote>(row.GetString(0)), Text(row, 1)),
            ("$id", draftId), ("$rfq", rfqId));

    public void Insert(Quote quote) => Execute(
        """
        INSERT INTO quotes (draft_id, rfq_id, status, draft, priced_lines, flags, net_total, list_total, approver_id, duplicate_of, updated_at)
        VALUES ($id, $rfq, $status, $draft, $lines, $flags, $net, $list, $approver, $duplicate, $at)
        """,
        ("$id", quote.Draft.DraftId), ("$rfq", quote.Draft.RfqId), ("$status", quote.Status.Name()),
        ("$draft", ToJson(quote.Draft)), ("$lines", ToJson(quote.Lines)), ("$flags", ToJson(quote.Flags)),
        ("$net", Number(quote.Totals?.Net)), ("$list", Number(quote.Totals?.List)),
        ("$approver", quote.ApproverId), ("$duplicate", quote.DuplicateOf), ("$at", Time(quote.UpdatedAt)));

    /// <summary>Saves the status and approver, the only fields the workflow changes.</summary>
    public void UpdateProgress(Quote quote) => Execute(
        "UPDATE quotes SET status = $status, approver_id = $approver, updated_at = $at WHERE draft_id = $id",
        ("$id", quote.Draft.DraftId), ("$status", quote.Status.Name()), ("$approver", quote.ApproverId), ("$at", Time(quote.UpdatedAt)));

    public IReadOnlyList<Approval> GetApprovals(string draftId) =>
        Query("SELECT stage, user_id, decision, comment, at FROM approvals WHERE draft_id = $id ORDER BY rowid",
            row => new Approval(row.GetString(0), row.GetString(1), row.GetString(2), Text(row, 3), ReadTime(row, 4)),
            ("$id", draftId));

    public void AddApproval(string draftId, Approval approval) => Execute(
        "INSERT INTO approvals (draft_id, stage, user_id, decision, comment, at) VALUES ($id, $stage, $user, $decision, $comment, $at)",
        ("$id", draftId), ("$stage", approval.Stage), ("$user", approval.UserId),
        ("$decision", approval.Decision), ("$comment", approval.Comment), ("$at", Time(approval.At)));

    public IReadOnlyList<AuditEntry> GetAudit(string draftId) =>
        Query(
            """
            SELECT id, draft_id, at, actor_id, actor_name, actor_role, action, changes, detail, comment
            FROM audit_log WHERE draft_id = $id ORDER BY id
            """,
            row => new AuditEntry(row.GetInt64(0), row.GetString(1), ReadTime(row, 2), row.GetString(3), Text(row, 4),
                Text(row, 5), row.GetString(6), FromJson<List<FieldChange>>(row.GetString(7)), Text(row, 8), Text(row, 9)),
            ("$id", draftId));

    /// <summary>The database assigns the id.</summary>
    public void AddAudit(AuditEntry entry) => Execute(
        """
        INSERT INTO audit_log (draft_id, at, actor_id, actor_name, actor_role, action, changes, detail, comment)
        VALUES ($id, $at, $actor, $name, $role, $action, $changes, $detail, $comment)
        """,
        ("$id", entry.DraftId), ("$at", Time(entry.At)), ("$actor", entry.ActorId), ("$name", entry.ActorName),
        ("$role", entry.ActorRole), ("$action", entry.Action), ("$changes", ToJson(entry.Changes)),
        ("$detail", entry.Detail), ("$comment", entry.Comment));

    private static Quote ReadQuote(SqliteDataReader row) => new()
    {
        Draft = FromJson<DraftQuote>(row.GetString(0)),
        Status = QuoteStatusNames.TryParse(row.GetString(1), out var status)
            ? status
            : throw new InvalidDataException($"Unknown quote status '{row.GetString(1)}'."),
        Lines = FromJson<List<PricedLine>>(row.GetString(2)),
        Flags = FromJson<List<ReviewFlag>>(row.GetString(3)),
        Totals = row.IsDBNull(4)
            ? null
            : new QuoteTotals(
                decimal.Parse(row.GetString(4), CultureInfo.InvariantCulture),
                decimal.Parse(row.GetString(5), CultureInfo.InvariantCulture)),
        ApproverId = Text(row, 6),
        DuplicateOf = Text(row, 7),
        UpdatedAt = ReadTime(row, 8)
    };

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private void Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(sql, parameters);
        command.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static string? Text(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private static string? Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string Time(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ReadTime(SqliteDataReader row, int column) =>
        DateTimeOffset.Parse(row.GetString(column), CultureInfo.InvariantCulture);

    private static string ToJson<T>(T value) => JsonSerializer.Serialize(value);

    private static T FromJson<T>(string json) =>
        JsonSerializer.Deserialize<T>(json) ?? throw new InvalidDataException("Unexpected null in the database.");
}
