using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace FastRag.Services;

/// <summary>Keeps documents, the text of their passages and settings in one SQLite file. The vectors are in Qdrant.</summary>
public sealed partial class Store
{
    private readonly string _connectionString;

    public Store(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString();

        Execute("""
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS documents (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                hash TEXT NOT NULL UNIQUE,
                pages INTEGER NOT NULL,
                selected INTEGER NOT NULL,
                reader INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS passages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                document_id INTEGER NOT NULL REFERENCES documents(id) ON DELETE CASCADE,
                page INTEGER NOT NULL,
                text TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS passages_document ON passages(document_id);
            CREATE VIRTUAL TABLE IF NOT EXISTS passage_words USING fts5(text, tokenize = 'porter unicode61');
            CREATE TRIGGER IF NOT EXISTS passages_added AFTER INSERT ON passages BEGIN
                INSERT INTO passage_words(rowid, text) VALUES (new.id, new.text);
            END;
            CREATE TRIGGER IF NOT EXISTS passages_removed AFTER DELETE ON passages BEGIN
                DELETE FROM passage_words WHERE rowid = old.id;
            END;
            """);

        // The first version kept the vectors here and did not record how a PDF was read.
        if (!HasColumn("documents", "reader")) Execute("ALTER TABLE documents ADD COLUMN reader INTEGER NOT NULL DEFAULT 0");
        if (HasColumn("passages", "vector")) Execute("ALTER TABLE passages DROP COLUMN vector");
    }

    private bool HasColumn(string table, string column) =>
        Query("SELECT 1 FROM pragma_table_info($table) WHERE name = $column", row => row.GetInt32(0), ("$table", table), ("$column", column)).Count > 0;

    public string? GetSetting(string key) =>
        Query("SELECT value FROM settings WHERE key = $key", row => row.GetString(0), ("$key", key)).FirstOrDefault();

    public void SetSetting(string key, string value) =>
        Execute("INSERT INTO settings VALUES ($key, $value) ON CONFLICT(key) DO UPDATE SET value = $value",
            ("$key", key), ("$value", value));

    public IReadOnlyList<Document> GetDocuments() =>
        Query("SELECT id, name, pages, selected, reader FROM documents ORDER BY id",
            row => new Document(row.GetInt64(0), row.GetString(1), row.GetInt32(2), row.GetBoolean(3), row.GetInt32(4)));

    public int CountPassages(long documentId) =>
        Query("SELECT count(*) FROM passages WHERE document_id = $id", row => row.GetInt32(0), ("$id", documentId))[0];

    public string? FindNameByHash(string hash) =>
        Query("SELECT name FROM documents WHERE hash = $hash", row => row.GetString(0), ("$hash", hash)).FirstOrDefault();

    /// <summary>Adds a document without passages. Until <see cref="MarkReady"/> is called, it counts as unfinished.</summary>
    public long AddDocument(string name, string hash, int pages, bool selected) =>
        Query("INSERT INTO documents (name, hash, pages, selected) VALUES ($name, $hash, $pages, $selected) RETURNING id",
            row => row.GetInt64(0), ("$name", name), ("$hash", hash), ("$pages", pages), ("$selected", selected))[0];

    /// <summary>Replaces all passages of a document, or none if any part fails. Returns their ids in the same order.</summary>
    public IReadOnlyList<long> ReplacePassages(long documentId, IReadOnlyList<Passage> passages)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        using (var remove = Command(connection, "UPDATE documents SET reader = 0 WHERE id = $id; DELETE FROM passages WHERE document_id = $id", ("$id", documentId)))
        {
            remove.Transaction = transaction;
            remove.ExecuteNonQuery();
        }

        var ids = new List<long>(passages.Count);
        foreach (var passage in passages)
        {
            using var add = Command(connection, "INSERT INTO passages (document_id, page, text) VALUES ($document, $page, $text) RETURNING id",
                ("$document", documentId), ("$page", passage.Page), ("$text", passage.Text));
            add.Transaction = transaction;
            ids.Add((long)add.ExecuteScalar()!);
        }

        transaction.Commit();
        return ids;
    }

    /// <summary>Records that a document's passages and vectors are complete, and which version of the reader made them.</summary>
    public void MarkReady(long id, int reader) =>
        Execute("UPDATE documents SET reader = $reader WHERE id = $id", ("$id", id), ("$reader", reader));

    public void SetSelected(long id, bool selected) =>
        Execute("UPDATE documents SET selected = $selected WHERE id = $id", ("$id", id), ("$selected", selected));

    public void DeleteDocument(long id) => Execute("DELETE FROM documents WHERE id = $id", ("$id", id));

    /// <summary>The selected documents' passages that share words with the question, best match first.</summary>
    public IReadOnlyList<long> SearchByWords(string question, int limit)
    {
        // Quoting each word stops FTS5 from reading the question as search syntax.
        var words = Word().Matches(question.ToLowerInvariant()).Select(match => match.Value)
            .Where(word => !CommonWords.Contains(word)).Distinct().Select(word => $"\"{word}\"").ToList();
        if (words.Count == 0) return [];

        return Query("""
            SELECT passages.id FROM passage_words
            JOIN passages ON passages.id = passage_words.rowid
            JOIN documents ON documents.id = passages.document_id
            WHERE passage_words MATCH $words AND documents.selected = 1
            ORDER BY passage_words.rank LIMIT $limit
            """, row => row.GetInt64(0), ("$words", string.Join(" OR ", words)), ("$limit", limit));
    }

    public IReadOnlyList<StoredPassage> GetPassages(IReadOnlyList<long> ids)
    {
        var found = ids.SelectMany(id => Query("""
            SELECT passages.id, document_id, documents.name, page, text FROM passages
            JOIN documents ON documents.id = document_id WHERE passages.id = $id
            """, row => new StoredPassage(row.GetInt64(0), row.GetInt64(1), row.GetString(2), row.GetInt32(3), row.GetString(4)),
            ("$id", id)));
        return [.. found];
    }

    /// <summary>All passages on one page of a document, in reading order.</summary>
    public IReadOnlyList<StoredPassage> GetPage(long documentId, int page) =>
        GetPassages(Query("SELECT id FROM passages WHERE document_id = $document AND page = $page ORDER BY id",
            row => row.GetInt64(0), ("$document", documentId), ("$page", page)));

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Execute(string sql, params (string Name, object Value)[] values)
    {
        using var connection = Open();
        using var command = Command(connection, sql, values);
        command.ExecuteNonQuery();
    }

    private List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params (string Name, object Value)[] values)
    {
        using var connection = Open();
        using var command = Command(connection, sql, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, params (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        return command;
    }

    private static readonly HashSet<string> CommonWords =
    [
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "do", "does", "for", "from", "how", "i", "in", "is",
        "it", "me", "my", "of", "on", "or", "should", "tell", "that", "the", "there", "this", "to", "was", "what",
        "when", "where", "which", "who", "why", "will", "with", "you",
    ];

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
