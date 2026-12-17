using Microsoft.Data.Sqlite;

namespace RidgelineQuotes.Api.Persistence;

/// <summary>Our own SQLite database. SAP and the reporting export are never written to.</summary>
public sealed class QuoteDatabase
{
    private const string Schema = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS quotes (
            draft_id     TEXT PRIMARY KEY,
            rfq_id       TEXT NOT NULL,
            status       TEXT NOT NULL,
            draft        TEXT NOT NULL, -- JSON, as received
            priced_lines TEXT NOT NULL, -- JSON
            flags        TEXT NOT NULL, -- JSON
            net_total    TEXT,          -- exact decimals; SQLite would store them as floating point
            list_total   TEXT,
            approver_id  TEXT,
            duplicate_of TEXT REFERENCES quotes (draft_id),
            updated_at   TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS quotes_by_rfq ON quotes (rfq_id);
        CREATE INDEX IF NOT EXISTS quotes_by_status ON quotes (status);

        CREATE TABLE IF NOT EXISTS approvals (
            draft_id TEXT NOT NULL REFERENCES quotes (draft_id),
            stage    TEXT NOT NULL,
            user_id  TEXT NOT NULL,
            decision TEXT NOT NULL,
            comment  TEXT,
            at       TEXT NOT NULL,
            PRIMARY KEY (draft_id, stage) -- one decision per stage
        );

        CREATE TABLE IF NOT EXISTS audit_log (
            id         INTEGER PRIMARY KEY AUTOINCREMENT,
            draft_id   TEXT NOT NULL REFERENCES quotes (draft_id),
            at         TEXT NOT NULL,
            actor_id   TEXT NOT NULL,
            actor_name TEXT,
            actor_role TEXT,
            action     TEXT NOT NULL,
            changes    TEXT NOT NULL, -- JSON: field, before, after
            detail     TEXT,
            comment    TEXT
        );
        CREATE INDEX IF NOT EXISTS audit_by_draft ON audit_log (draft_id);

        CREATE TRIGGER IF NOT EXISTS audit_log_no_update BEFORE UPDATE ON audit_log
        BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
        CREATE TRIGGER IF NOT EXISTS audit_log_no_delete BEFORE DELETE ON audit_log
        BEGIN SELECT RAISE(ABORT, 'audit_log is append-only'); END;
        """;

    private readonly string _connectionString;

    public QuoteDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = Schema;
        command.ExecuteNonQuery();
    }

    public QuoteSession Read() => new(Open(), write: false);

    /// <summary>Takes the write lock at once, so what the session reads cannot change before it commits.</summary>
    public QuoteSession Write() => new(Open(), write: true);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}
