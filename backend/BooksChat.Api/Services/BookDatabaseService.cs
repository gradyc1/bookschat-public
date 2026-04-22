using System.Text.Json;
using System.Text.RegularExpressions;
using BooksChat.Api.Options;
using Microsoft.Extensions.Options;
using MySqlConnector;

namespace BooksChat.Api.Services;

/// <summary>
/// All SQL used for RAG retrieval and for OpenAI tool execution lives here so the chat layer
/// stays focused on message/tool orchestration.
/// </summary>
public sealed class BookDatabaseService(IOptions<AppSettings> options)
{
    private readonly string _connectionString = options.Value.MySqlConnectionString;

    /// <summary>
    /// Retrieval-augmented context: keyword LIKE across columns, plus title-focused matches for
    /// quoted phrases and Title Case multi-word phrases (e.g. "Bird Box"), then tops up with
    /// highly rated books. This is a partial snapshot — not the full catalog.
    /// </summary>
    public async Task<string> BuildRagContextAsync(string userMessage, CancellationToken cancellationToken)
    {
        var tokens = userMessage
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(w => w.Length > 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .ToArray();

        await using var conn = new MySqlConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        var rows = new List<Dictionary<string, object?>>();
        var seenIds = new HashSet<int>();

        void AddRow(Dictionary<string, object?> dict)
        {
            var id = Convert.ToInt32(dict["id"]);
            if (seenIds.Add(id))
                rows.Add(dict);
        }

        if (tokens.Length > 0)
        {
            await using (var cmd = conn.CreateCommand())
            {
                var likes = new List<string>();
                for (var i = 0; i < tokens.Length; i++)
                {
                    var p = $"@t{i}";
                    likes.Add(
                        $"(title LIKE {p} OR author LIKE {p} OR genre LIKE {p} OR themes LIKE {p} OR description LIKE {p})");
                    cmd.Parameters.AddWithValue($"t{i}", "%" + tokens[i] + "%");
                }

                cmd.CommandText = $"""
                    SELECT id, title, author, genre, themes, description, pages, avg_rating, year
                    FROM books
                    WHERE {string.Join(" OR ", likes)}
                    ORDER BY avg_rating DESC
                    LIMIT 12
                    """;
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                    AddRow(ReadBookRow(reader));
            }
        }

        /* Title-focused RAG: quoted strings and Title Case phrases (e.g. Bird Box) */
        foreach (var phrase in ExtractTitleSearchCandidates(userMessage).Take(8))
        {
            await using var titleCmd = conn.CreateCommand();
            titleCmd.CommandText = """
                SELECT id, title, author, genre, themes, description, pages, avg_rating, year
                FROM books
                WHERE title LIKE @phrase
                ORDER BY avg_rating DESC
                LIMIT 8
                """;
            titleCmd.Parameters.AddWithValue("phrase", "%" + phrase + "%");
            await using var tr = await titleCmd.ExecuteReaderAsync(cancellationToken);
            while (await tr.ReadAsync(cancellationToken))
                AddRow(ReadBookRow(tr));
        }

        if (rows.Count < 8)
        {
            await using var fill = conn.CreateCommand();
            fill.CommandText = """
                SELECT id, title, author, genre, themes, description, pages, avg_rating, year
                FROM books
                ORDER BY avg_rating DESC
                LIMIT 12
                """;
            await using var reader = await fill.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                AddRow(ReadBookRow(reader));
        }

        return JsonSerializer.Serialize(rows.Take(15));
    }

    /// <summary>
    /// Phrases that may be book titles: double/single-quoted text, or two+ Title Case words (e.g. Bird Box).
    /// </summary>
    private static List<string> ExtractTitleSearchCandidates(string message)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? s)
        {
            if (string.IsNullOrWhiteSpace(s)) return;
            s = s.Trim();
            if (s.Length < 2 || s.Length > 120) return;
            if (seen.Add(s))
                results.Add(s);
        }

        foreach (Match m in Regex.Matches(message, "\"([^\"]{2,120})\""))
            TryAdd(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(message, "'([^']{2,120})'"))
            TryAdd(m.Groups[1].Value);
        foreach (Match m in Regex.Matches(message, @"\b([A-Z][a-z]+(?:\s+[A-Z][a-z]+)+)\b"))
            TryAdd(m.Groups[1].Value);

        return results;
    }

    public async Task<string> SearchBooksAsync(JsonElement args, CancellationToken cancellationToken)
    {
        string? title = null;
        string? genre = null;
        string? theme = null;
        int? maxPages = null;
        decimal? minRating = null;

        if (args.TryGetProperty("title", out var tit) && tit.ValueKind == JsonValueKind.String)
            title = tit.GetString();
        if (args.TryGetProperty("genre", out var g) && g.ValueKind == JsonValueKind.String)
            genre = g.GetString();
        if (args.TryGetProperty("theme", out var th) && th.ValueKind == JsonValueKind.String)
            theme = th.GetString();
        if (args.TryGetProperty("max_pages", out var mp) && mp.ValueKind == JsonValueKind.Number && mp.TryGetInt32(out var mpi))
            maxPages = mpi;
        if (args.TryGetProperty("min_rating", out var mr) && mr.ValueKind == JsonValueKind.Number && mr.TryGetDecimal(out var mrd))
            minRating = mrd;

        await using var conn = new MySqlConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, author, genre, themes, description, pages, avg_rating, year
            FROM books
            WHERE (@title IS NULL OR title LIKE @title)
              AND (@genre IS NULL OR genre LIKE @genre)
              AND (@theme IS NULL OR themes LIKE @theme)
              AND (@max_pages IS NULL OR pages <= @max_pages)
              AND (@min_rating IS NULL OR avg_rating >= @min_rating)
            ORDER BY avg_rating DESC
            LIMIT 5
            """;
        cmd.Parameters.AddWithValue("title", string.IsNullOrWhiteSpace(title) ? DBNull.Value : "%" + title + "%");
        cmd.Parameters.AddWithValue("genre", string.IsNullOrWhiteSpace(genre) ? DBNull.Value : "%" + genre + "%");
        cmd.Parameters.AddWithValue("theme", string.IsNullOrWhiteSpace(theme) ? DBNull.Value : "%" + theme + "%");
        cmd.Parameters.AddWithValue("max_pages", maxPages.HasValue ? maxPages.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("min_rating", minRating.HasValue ? minRating.Value : DBNull.Value);

        var list = new List<Dictionary<string, object?>>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            list.Add(ReadBookRow(reader));

        return JsonSerializer.Serialize(list);
    }

    public async Task<string> AddToListAsync(JsonElement args, CancellationToken cancellationToken)
    {
        if (!args.TryGetProperty("book_id", out var idEl) || idEl.ValueKind != JsonValueKind.Number ||
            !idEl.TryGetInt32(out var bookId))
            return """{"ok":false,"error":"book_id required"}""";

        await using var conn = new MySqlConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using (var exists = conn.CreateCommand())
        {
            exists.CommandText = "SELECT COUNT(*) FROM books WHERE id=@id";
            exists.Parameters.AddWithValue("id", bookId);
            var count = Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken));
            if (count == 0)
                return $$"""{"ok":false,"error":"No book with id {{bookId}}"}""";
        }

        await using (var dup = conn.CreateCommand())
        {
            dup.CommandText = "SELECT COUNT(*) FROM user_list WHERE book_id=@bid";
            dup.Parameters.AddWithValue("bid", bookId);
            if (Convert.ToInt32(await dup.ExecuteScalarAsync(cancellationToken)) > 0)
                return $$"""{"ok":false,"error":"Book {{bookId}} is already on your list"}""";
        }

        await using (var ins = conn.CreateCommand())
        {
            ins.CommandText = "INSERT INTO user_list (book_id, status) VALUES (@bid, 'to_read')";
            ins.Parameters.AddWithValue("bid", bookId);
            await ins.ExecuteNonQueryAsync(cancellationToken);
        }

        return $$"""{"ok":true,"book_id":{{bookId}},"status":"to_read"}""";
    }

    public async Task<string> MarkAsReadAsync(JsonElement args, CancellationToken cancellationToken)
    {
        if (!args.TryGetProperty("book_id", out var idEl) || idEl.ValueKind != JsonValueKind.Number ||
            !idEl.TryGetInt32(out var bookId))
            return """{"ok":false,"error":"book_id required"}""";

        if (!args.TryGetProperty("rating", out var rEl) || rEl.ValueKind != JsonValueKind.Number ||
            !rEl.TryGetInt32(out var rating) || rating is < 1 or > 5)
            return """{"ok":false,"error":"rating must be an integer 1-5"}""";

        await using var conn = new MySqlConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE user_list
            SET status='read', user_rating=@rating
            WHERE book_id=@bid
            """;
        cmd.Parameters.AddWithValue("rating", rating);
        cmd.Parameters.AddWithValue("bid", bookId);
        var affected = await cmd.ExecuteNonQueryAsync(cancellationToken);
        if (affected == 0)
            return $$"""{"ok":false,"error":"No list row for book_id {{bookId}}; add it first or check the id."}""";

        return $$"""{"ok":true,"book_id":{{bookId}},"status":"read","user_rating":{{rating}}}""";
    }

    public async Task<string> GetMyListAsync(CancellationToken cancellationToken)
    {
        await using var conn = new MySqlConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT ul.id AS list_id, ul.book_id, ul.status, ul.user_rating, ul.date_added,
                   b.title, b.author, b.genre, b.pages, b.avg_rating, b.year
            FROM user_list ul
            JOIN books b ON b.id = ul.book_id
            ORDER BY ul.date_added DESC
            """;

        var list = new List<Dictionary<string, object?>>();
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(new Dictionary<string, object?>
            {
                ["list_id"] = reader.GetInt32(reader.GetOrdinal("list_id")),
                ["book_id"] = reader.GetInt32(reader.GetOrdinal("book_id")),
                ["status"] = reader.GetString(reader.GetOrdinal("status")),
                ["user_rating"] = reader.IsDBNull(reader.GetOrdinal("user_rating"))
                    ? null
                    : reader.GetInt32(reader.GetOrdinal("user_rating")),
                ["date_added"] = reader.GetDateTime(reader.GetOrdinal("date_added")).ToString("o"),
                ["title"] = reader.GetString(reader.GetOrdinal("title")),
                ["author"] = reader.GetString(reader.GetOrdinal("author")),
                ["genre"] = reader.IsDBNull(reader.GetOrdinal("genre")) ? null : reader.GetString(reader.GetOrdinal("genre")),
                ["pages"] = reader.IsDBNull(reader.GetOrdinal("pages")) ? null : reader.GetInt32(reader.GetOrdinal("pages")),
                ["avg_rating"] = reader.IsDBNull(reader.GetOrdinal("avg_rating"))
                    ? null
                    : reader.GetDecimal(reader.GetOrdinal("avg_rating")),
                ["year"] = reader.IsDBNull(reader.GetOrdinal("year")) ? null : reader.GetInt32(reader.GetOrdinal("year"))
            });
        }

        return JsonSerializer.Serialize(list);
    }

    private static Dictionary<string, object?> ReadBookRow(MySqlDataReader reader)
    {
        return new Dictionary<string, object?>
        {
            ["id"] = reader.GetInt32(reader.GetOrdinal("id")),
            ["title"] = reader.GetString(reader.GetOrdinal("title")),
            ["author"] = reader.GetString(reader.GetOrdinal("author")),
            ["genre"] = reader.IsDBNull(reader.GetOrdinal("genre")) ? null : reader.GetString(reader.GetOrdinal("genre")),
            ["themes"] = reader.IsDBNull(reader.GetOrdinal("themes")) ? null : reader.GetString(reader.GetOrdinal("themes")),
            ["description"] = reader.IsDBNull(reader.GetOrdinal("description"))
                ? null
                : reader.GetString(reader.GetOrdinal("description")),
            ["pages"] = reader.IsDBNull(reader.GetOrdinal("pages")) ? null : reader.GetInt32(reader.GetOrdinal("pages")),
            ["avg_rating"] = reader.IsDBNull(reader.GetOrdinal("avg_rating"))
                ? null
                : reader.GetDecimal(reader.GetOrdinal("avg_rating")),
            ["year"] = reader.IsDBNull(reader.GetOrdinal("year")) ? null : reader.GetInt32(reader.GetOrdinal("year"))
        };
    }
}
