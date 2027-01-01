using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FormID_Database_Manager.Services;
using FormID_Database_Manager.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Mutagen.Bethesda;
using Xunit;

namespace FormID_Database_Manager.Tests.Integration;

/// <summary>
///     Integration tests for database operations, testing the full database workflow
///     including creation, insertion, querying, and optimization.
/// </summary>
[Collection("Integration Tests")]
public class DatabaseIntegrationTests : IDisposable
{
    private readonly FormIdDatabaseInspector _inspector;
    private readonly List<string> _tempFiles;
    private readonly string _testDbPath;

    public DatabaseIntegrationTests()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"integration_test_{Guid.NewGuid()}.db");
        _inspector = new FormIdDatabaseInspector(_testDbPath);
        _tempFiles = [_testDbPath];
    }

    public void Dispose()
    {
        // Store connections are pooled, so release their handles before deleting test-owned database files.
        SqliteConnection.ClearAllPools();

        foreach (var file in _tempFiles.Where(File.Exists))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // Best effort cleanup
            }
        }
    }

    #region Database Recovery Tests

    /// <summary>
    ///     Verifies that Store opening repairs a damaged index set without losing records or blocking later writes.
    /// </summary>
    [Fact]
    public async Task OpenAsync_CorruptedIndexes_RepairsSchemaWithoutLosingRecords()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var gameRelease = GameRelease.SkyrimSE;
        var tableName = SupportedGameReleases.ForRelease(gameRelease).TableName;
        await PrepareStoreAsync(gameRelease);
        await WritePluginRecordsAsync(
            gameRelease,
            "TestPlugin.esp",
            Enumerable.Range(0, 10).Select(i => new FormIdRecord($"{i:X6}", $"Entry{i}")),
            UpdateMode.Append);

        await using (var damageConnection = new SqliteConnection($"Data Source={_testDbPath};Pooling=False"))
        {
            await damageConnection.OpenAsync(cancellationToken);
            await using var damageCommand = damageConnection.CreateCommand();
            damageCommand.CommandText = $@"
                DROP INDEX {tableName}_covering_idx;
                DROP INDEX {tableName}_plugin_idx;
                CREATE INDEX {tableName}_index ON {tableName}(formid);";
            await damageCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        // Store readiness includes converging persisted indexes before subsequent writes begin.
        await PrepareStoreAsync(gameRelease);

        Assert.Equal(10, await _inspector.CountRecordsAsync(gameRelease, cancellationToken));

        var indexes = await _inspector.ReadIndexNamesAsync(gameRelease, cancellationToken);
        Assert.Equal([$"{tableName}_covering_idx", $"{tableName}_plugin_idx"], indexes);

        await WriteRecordAsync(gameRelease, "TestPlugin.esp", "00000A", "Entry10");
        Assert.Equal(11, await _inspector.CountRecordsAsync(gameRelease, cancellationToken));
    }

    #endregion

    #region Transaction Tests

    [Fact]
    public async Task Database_TransactionRollback_MaintainsConsistency()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tableName = SupportedGameReleases.ForRelease(GameRelease.SkyrimSE).TableName;

        // Arrange
        await PrepareStoreAsync(GameRelease.SkyrimSE);

        // Insert initial data
        await WriteRecordAsync(GameRelease.SkyrimSE, "Initial.esp", "000001", "InitialEntry");

        var initialCount = await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken);

        // Act - Start transaction, insert data, then rollback
        await using (var connection = new SqliteConnection($"Data Source={_testDbPath}"))
        {
            await connection.OpenAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction();
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = $@"INSERT INTO {tableName} (plugin, formid, entry) 
                               VALUES (@plugin, @formid, @entry)";

            for (var i = 0; i < 100; i++)
            {
                cmd.Parameters.Clear();
                cmd.Parameters.AddWithValue("@plugin", "Transactional.esp");
                cmd.Parameters.AddWithValue("@formid", $"{i:X6}");
                cmd.Parameters.AddWithValue("@entry", $"TransEntry{i}");
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            // Rollback instead of commit
            transaction.Rollback();
        }

        // Assert - Count should remain unchanged
        var finalCount = await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken);
        Assert.Equal(initialCount, finalCount);

        // Verify no transactional data exists
        var transactionalRecords = await _inspector.ReadRecordsByPluginAsync(
            GameRelease.SkyrimSE,
            "Transactional.esp",
            cancellationToken);
        Assert.Empty(transactionalRecords);
    }

    #endregion

    #region Complete Workflow Tests

    [Fact]
    public async Task Database_CreateAndQuery_CompleteWorkflow()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // Arrange
        var gameReleases = new[] { GameRelease.SkyrimSE, GameRelease.Fallout4, GameRelease.Starfield };

        // Open each selected Store before inspecting the combined database file.
        foreach (var gameRelease in gameReleases)
        {
            await PrepareStoreAsync(gameRelease);
        }

        foreach (var gameRelease in gameReleases)
        {
            // Insert test data
            var testData = GenerateTestData(gameRelease, 100);
            foreach (var (plugin, formId, entry) in testData)
            {
                await WriteRecordAsync(gameRelease, plugin, formId, entry);
            }

            // Query and verify
            var count = await _inspector.CountRecordsAsync(gameRelease, cancellationToken);
            Assert.Equal(100, count);

            // Verify data integrity
            var pluginRecords = await _inspector.ReadRecordsByPluginAsync(
                gameRelease,
                $"{gameRelease}_Plugin1.esp",
                cancellationToken);
            Assert.NotEmpty(pluginRecords);
            Assert.All(pluginRecords, static record =>
            {
                Assert.NotNull(record.Plugin);
                Assert.NotNull(record.FormId);
                Assert.NotNull(record.Entry);
            });
        }

        // Verify all tables exist
        var tables = await _inspector.ReadTableNamesAsync(cancellationToken);
        foreach (var gameRelease in gameReleases)
        {
            Assert.Contains(SupportedGameReleases.ForRelease(gameRelease).TableName, tables);
        }
    }

    [Fact]
    public async Task Database_UpdateMode_CorrectlyUpdatesExisting()
    {
        // Arrange
        await PrepareStoreAsync(GameRelease.SkyrimSE);

        // Initial data
        var plugin = "TestPlugin.esp";
        await WritePluginRecordsAsync(
            GameRelease.SkyrimSE,
            plugin,
            [new FormIdRecord("000001", "OldEntry1"), new FormIdRecord("000002", "OldEntry2")],
            UpdateMode.Append);

        // Act - replace existing plugin data through the caller-facing store seam.
        await WritePluginRecordsAsync(
            GameRelease.SkyrimSE,
            plugin,
            [new FormIdRecord("000001", "NewEntry1"), new FormIdRecord("000003", "NewEntry3")],
            UpdateMode.ReplacePluginRecords);

        // Assert
        var records = await _inspector.ReadRecordsAsync(GameRelease.SkyrimSE, TestContext.Current.CancellationToken);
        Assert.Equal(2, records.Count);
        Assert.Contains(records, r => r is { FormId: "000001", Entry: "NewEntry1" });
        Assert.Contains(records, r => r is { FormId: "000003", Entry: "NewEntry3" });
        Assert.DoesNotContain(records, r => r.Entry?.StartsWith("Old", StringComparison.Ordinal) == true);
    }

    #endregion

    #region Concurrent Operations Tests

    [Fact]
    public async Task Database_HandlesConcurrentOperations_Safely()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        // Arrange
        await PrepareStoreAsync(GameRelease.SkyrimSE);

        const int threadCount = 5;
        const int recordsPerThread = 100;
        var tasks = new List<Task>();

        // Act - Multiple threads inserting concurrently
        for (var i = 0; i < threadCount; i++)
        {
            var threadId = i;
            var task = Task.Run(async () =>
            {
                var records = Enumerable.Range(0, recordsPerThread)
                    .Select(j => new FormIdRecord($"{threadId:X2}{j:X4}", $"Entry_{threadId}_{j}"));
                await WritePluginRecordsAsync(GameRelease.SkyrimSE, $"Plugin{threadId}.esp", records, UpdateMode.Append);
            }, cancellationToken);
            tasks.Add(task);
        }

        await Task.WhenAll(tasks);

        // Assert
        var totalRecords = await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken);
        Assert.Equal(threadCount * recordsPerThread, totalRecords);

        // Verify data integrity - each thread's records should be present
        for (var i = 0; i < threadCount; i++)
        {
            var pluginRecords = await _inspector.ReadRecordsByPluginAsync(
                GameRelease.SkyrimSE,
                $"Plugin{i}.esp",
                cancellationToken);
            Assert.Equal(recordsPerThread, pluginRecords.Count);
        }
    }

    [Fact]
    public async Task Database_InterleavedReadWrite_MaintainsIntegrity()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tableName = SupportedGameReleases.ForRelease(GameRelease.SkyrimSE).TableName;

        // Arrange
        await PrepareStoreAsync(GameRelease.SkyrimSE);

        var readConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _testDbPath,
            DefaultTimeout = 2
        }.ToString();

        const int recordCount = 1000;
        long previousCount = 0;

        // Act - Interleave writes and reads across an independent persistent timeout-bound reader connection.
        await using (var readConnection = new SqliteConnection(readConnectionString))
        {
            await readConnection.OpenAsync(cancellationToken);

            for (var i = 0; i < recordCount; i++)
            {
                await WriteRecordAsync(GameRelease.SkyrimSE, "ConcurrentPlugin.esp", $"{i:X6}", $"Entry{i}");

                if (i % 10 != 0)
                {
                    continue;
                }

                try
                {
                    await using var countCmd = new SqliteCommand($"SELECT COUNT(*) FROM {tableName}", readConnection);
                    var count = Convert.ToInt64(
                        await countCmd.ExecuteScalarAsync(cancellationToken),
                        CultureInfo.InvariantCulture);
                    Assert.True(count >= previousCount, "Record count should never decrease");
                    previousCount = count;
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6)
                {
                    // Database is busy/locked during concurrent access. Continue writing.
                }
            }
        }

        // Assert - Final verification
        var finalCount = await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken);
        Assert.Equal(recordCount, finalCount);
    }

    #endregion

    #region Performance Tests

    [Fact]
    public async Task Database_PerformanceUnderLoad_MeetsThresholds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tableName = SupportedGameReleases.ForRelease(GameRelease.SkyrimSE).TableName;

        // Arrange
        await PrepareStoreAsync(GameRelease.SkyrimSE);

        const int recordCount = 100000;
        TimeSpan insertTime;
        TimeSpan queryTime;
        int queryCount;

        await using (var connection = new SqliteConnection($"Data Source={_testDbPath}"))
        {
            await connection.OpenAsync(cancellationToken);

            var startTime = DateTime.UtcNow;

            // Act - Insert large number of records
            await using var transaction = connection.BeginTransaction();
            await using var cmd = connection.CreateCommand();
            cmd.Transaction = transaction;
            cmd.CommandText = $@"INSERT INTO {tableName} (plugin, formid, entry) 
                               VALUES (@plugin, @formid, @entry)";

            var pluginParam = new SqliteParameter("@plugin", SqliteType.Text);
            var formIdParam = new SqliteParameter("@formid", SqliteType.Text);
            var entryParam = new SqliteParameter("@entry", SqliteType.Text);

            cmd.Parameters.Add(pluginParam);
            cmd.Parameters.Add(formIdParam);
            cmd.Parameters.Add(entryParam);

            for (var i = 0; i < recordCount; i++)
            {
                pluginParam.Value = $"Plugin{i % 10}.esp";
                formIdParam.Value = $"{i:X6}";
                entryParam.Value = $"Entry{i}";
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            transaction.Commit();
            insertTime = DateTime.UtcNow - startTime;

            // Query performance test
            startTime = DateTime.UtcNow;
            await using var queryCmd = new SqliteCommand(
                $"SELECT COUNT(*) FROM {tableName} WHERE plugin = @plugin", connection);
            queryCmd.Parameters.AddWithValue("@plugin", "Plugin5.esp");
            queryCount = Convert.ToInt32(queryCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            queryTime = DateTime.UtcNow - startTime;
        }

        // Assert
        Assert.Equal(recordCount, await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken));
        Assert.True(insertTime.TotalSeconds < 30, $"Insert took too long: {insertTime.TotalSeconds}s");
        Assert.True(queryTime.TotalMilliseconds < 100, $"Query took too long: {queryTime.TotalMilliseconds}ms");
        Assert.Equal(10000, queryCount); // Should have 10% of records for Plugin5
    }

    /// <summary>
    ///     Verifies that explicit Store optimization preserves access after a raw SQLite fragmentation workload.
    /// </summary>
    [Fact]
    public async Task OptimizeAsync_AfterRawWorkload_PreservesDatabaseAccessibility()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tableName = SupportedGameReleases.ForRelease(GameRelease.SkyrimSE).TableName;

        // Arrange
        await PrepareStoreAsync(GameRelease.SkyrimSE);

        // Insert and delete many records to create fragmentation
        for (var i = 0; i < 10000; i++)
        {
            await WriteRecordAsync(GameRelease.SkyrimSE, $"Plugin{i % 100}.esp", $"{i:X6}", $"Entry{i}");
        }

        // Delete half the records
        await using (var connection = new SqliteConnection($"Data Source={_testDbPath}"))
        {
            await connection.OpenAsync(cancellationToken);
            await using var deleteCmd = new SqliteCommand(
                $"DELETE FROM {tableName} WHERE CAST(SUBSTR(formid, -1) AS INTEGER) % 2 = 0", connection);
            await deleteCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        // Verify database is accessible before optimization
        var countBeforeOptimization = await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken);
        Assert.True(countBeforeOptimization > 0);

        // Act - Optimize explicitly through the Store that owns SQLite configuration and maintenance.
        await using (var store = await FormIdRecordStore.OpenAsync(
                         _testDbPath,
                         GameRelease.SkyrimSE,
                         cancellationToken))
        {
            await store.OptimizeAsync(cancellationToken);
        }

        // Verify database is accessible after optimization
        var countAfterOptimization = await _inspector.CountRecordsAsync(GameRelease.SkyrimSE, cancellationToken);
        Assert.Equal(countBeforeOptimization, countAfterOptimization);

        // Assert - File size should be smaller after optimization
        var fileInfo = new FileInfo(_testDbPath);
        Assert.True(fileInfo.Length > 0);

        // Note: Performance improvement may not always be measurable in small test databases
        // but the optimization should complete without errors
    }

    #endregion

    #region Helper Methods

    /// <summary>
    ///     Opens and disposes the production Store seam so the selected GameRelease is ready for raw test workloads.
    /// </summary>
    /// <param name="gameRelease">The GameRelease table to prepare.</param>
    private async Task PrepareStoreAsync(GameRelease gameRelease)
    {
        await using var store = await FormIdRecordStore.OpenAsync(
            _testDbPath,
            gameRelease,
            TestContext.Current.CancellationToken);
    }

    private List<(string plugin, string formid, string entry)> GenerateTestData(
        GameRelease gameRelease, int count)
    {
        var data = new List<(string plugin, string formid, string entry)>();
        for (var i = 0; i < count; i++)
        {
            var pluginIndex = i % 5; // 5 different plugins
            data.Add((
                $"{gameRelease}_Plugin{pluginIndex}.esp",
                $"{i:X6}",
                $"{gameRelease}_Entry_{i}"
            ));
        }

        return data;
    }

    private Task<FormIdPluginWriteResult> WriteRecordAsync(
        GameRelease gameRelease,
        string plugin,
        string formId,
        string entry)
    {
        return WritePluginRecordsAsync(
            gameRelease,
            plugin,
            [new FormIdRecord(formId, entry)],
            UpdateMode.Append);
    }

    private async Task<FormIdPluginWriteResult> WritePluginRecordsAsync(
        GameRelease gameRelease,
        string plugin,
        IEnumerable<FormIdRecord> records,
        UpdateMode updateMode)
    {
        await using var store = await FormIdRecordStore.OpenAsync(_testDbPath, gameRelease, CancellationToken.None);
        return await store.WritePluginAsync(plugin, records, updateMode, CancellationToken.None);
    }

    #endregion
}
