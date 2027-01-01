using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FormID_Database_Manager.Services;
using Microsoft.Data.Sqlite;
using Mutagen.Bethesda;

namespace FormID_Database_Manager.Tests.Helpers;

/// <summary>
///     One FormID row read directly from a persisted SQLite database during test verification.
/// </summary>
/// <param name="Plugin">The Plugin value stored with the row.</param>
/// <param name="FormId">The FormID value stored with the row.</param>
/// <param name="Entry">The Entry value stored with the row.</param>
internal readonly record struct PersistedFormIdRecord(string? Plugin, string? FormId, string? Entry);

/// <summary>
///     Path-bound, strictly read-only SQLite inspector for verifying persisted FormID Record Store state in tests
///     without reopening <see cref="FormIdRecordStore" /> or leaking pooled file handles (ADR-0001, ADR-0003).
/// </summary>
internal sealed class FormIdDatabaseInspector
{
    private readonly string _databasePath;

    /// <summary>
    ///     Binds an inspector to a SQLite database file path.
    /// </summary>
    /// <param name="databasePath">The target SQLite database path. Must not be blank.</param>
    /// <exception cref="ArgumentException"><paramref name="databasePath" /> is null, empty, or whitespace.</exception>
    /// <remarks>
    ///     Does not check file existence at construction time so tests may bind a path before creating the database;
    ///     every query opens <see cref="SqliteOpenMode.ReadOnly" /> and fails loudly if the file does not exist.
    /// </remarks>
    public FormIdDatabaseInspector(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = databasePath;
    }

    /// <summary>
    ///     Reads all persisted rows for a Supported GameRelease ordered by <c>id</c>.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose table to read.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>All persisted rows in insertion order.</returns>
    public async Task<IReadOnlyList<PersistedFormIdRecord>> ReadRecordsAsync(
        GameRelease gameRelease,
        CancellationToken cancellationToken = default)
    {
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT plugin, formid, entry FROM {tableName} ORDER BY id";

        return await ReadRecordsCoreAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Reads persisted rows for a Supported GameRelease matching <paramref name="pluginName" />
    ///     case-insensitively (<c>COLLATE NOCASE</c>), ordered by <c>id</c>.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose table to read.</param>
    /// <param name="pluginName">The Plugin name to match case-insensitively. Must not be blank.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>The matching persisted rows in insertion order.</returns>
    /// <exception cref="ArgumentException"><paramref name="pluginName" /> is null, empty, or whitespace.</exception>
    public async Task<IReadOnlyList<PersistedFormIdRecord>> ReadRecordsByPluginAsync(
        GameRelease gameRelease,
        string pluginName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginName);
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT plugin, formid, entry FROM {tableName} WHERE plugin COLLATE NOCASE = @plugin ORDER BY id";
        command.Parameters.AddWithValue("@plugin", pluginName);

        return await ReadRecordsCoreAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Reads distinct non-null Plugin names for a Supported GameRelease as a case-insensitive set.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose table to read.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>A case-insensitive set of distinct non-null Plugin names.</returns>
    public async Task<IReadOnlySet<string>> ReadDistinctPluginsAsync(
        GameRelease gameRelease,
        CancellationToken cancellationToken = default)
    {
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT DISTINCT plugin FROM {tableName} WHERE plugin IS NOT NULL ORDER BY plugin COLLATE NOCASE";

        var plugins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            plugins.Add(reader.GetString(0));
        }

        return plugins;
    }

    /// <summary>
    ///     Counts total persisted rows in a Supported GameRelease table.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose table to count.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>The total row count in the Supported GameRelease table.</returns>
    public async Task<long> CountRecordsAsync(
        GameRelease gameRelease,
        CancellationToken cancellationToken = default)
    {
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {tableName}";

        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     Reads non-internal (<c>name NOT LIKE 'sqlite_%'</c>) table names from <c>sqlite_master</c>, ordered by name.
    /// </summary>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>The ordered list of non-internal table names.</returns>
    public async Task<IReadOnlyList<string>> ReadTableNamesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name";

        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    /// <summary>
    ///     Checks whether the table for a Supported GameRelease exists in <c>sqlite_master</c>.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose table to check.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns><see langword="true" /> when the Supported GameRelease table exists; otherwise <see langword="false" />.</returns>
    public Task<bool> TableExistsAsync(
        GameRelease gameRelease,
        CancellationToken cancellationToken = default)
    {
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;
        return TableExistsAsync(tableName, cancellationToken);
    }

    /// <summary>
    ///     Checks whether a table with the exact name <paramref name="tableName" /> exists in <c>sqlite_master</c>
    ///     (for example <c>sqlite_stat1</c>).
    /// </summary>
    /// <param name="tableName">The exact SQLite table name to check. Must not be blank.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns><see langword="true" /> when the table exists; otherwise <see langword="false" />.</returns>
    /// <exception cref="ArgumentException"><paramref name="tableName" /> is null, empty, or whitespace.</exception>
    public async Task<bool> TableExistsAsync(
        string tableName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await TableExistsCoreAsync(connection, tableName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    ///     Reads index names for a Supported GameRelease table from <c>sqlite_master</c>, ordered by name.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose indexes to read.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>The ordered list of index names on the Supported GameRelease table.</returns>
    public async Task<IReadOnlyList<string>> ReadIndexNamesAsync(
        GameRelease gameRelease,
        CancellationToken cancellationToken = default)
    {
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = @table_name ORDER BY name";
        command.Parameters.AddWithValue("@table_name", tableName);

        var indexes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            indexes.Add(reader.GetString(0));
        }

        return indexes;
    }

    /// <summary>
    ///     Reports whether <c>sqlite_stat1</c> contains optimization statistics for a Supported GameRelease table.
    ///     Returns <see langword="false" /> without throwing when <c>sqlite_stat1</c> does not yet exist.
    /// </summary>
    /// <param name="gameRelease">The Supported GameRelease whose statistics to check.</param>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>
    ///     <see langword="true" /> when <c>sqlite_stat1</c> exists and contains rows for the table; otherwise
    ///     <see langword="false" />.
    /// </returns>
    public async Task<bool> HasOptimizationStatisticsAsync(
        GameRelease gameRelease,
        CancellationToken cancellationToken = default)
    {
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;

        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        // Unoptimized databases have no sqlite_stat1 table; checking sqlite_master first keeps this query clean
        // instead of throwing "no such table: sqlite_stat1".
        if (!await TableExistsCoreAsync(connection, "sqlite_stat1", cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_stat1 WHERE tbl = @table_name";
        command.Parameters.AddWithValue("@table_name", tableName);

        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>
    ///     Reads the database's current <c>PRAGMA journal_mode</c> value.
    /// </summary>
    /// <param name="cancellationToken">Token to monitor for cancellation.</param>
    /// <returns>The reported SQLite journal mode string.</returns>
    public async Task<string> ReadJournalModeAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenReadOnlyConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";

        return Convert.ToString(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private async Task<SqliteConnection> OpenReadOnlyConnectionAsync(CancellationToken cancellationToken)
    {
        // Unpooled ReadOnly connections never create missing files, never run DDL or write PRAGMAs, and never
        // retain pooled Windows file handles across temp-directory cleanup.
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<IReadOnlyList<PersistedFormIdRecord>> ReadRecordsCoreAsync(
        SqliteCommand command,
        CancellationToken cancellationToken)
    {
        var records = new List<PersistedFormIdRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(new PersistedFormIdRecord(
                GetNullableString(reader, 0),
                GetNullableString(reader, 1),
                GetNullableString(reader, 2)));
        }

        return records;
    }

    private static async Task<bool> TableExistsCoreAsync(
        SqliteConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table_name";
        command.Parameters.AddWithValue("@table_name", tableName);

        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture) > 0;
    }

    private static string? GetNullableString(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }
}
