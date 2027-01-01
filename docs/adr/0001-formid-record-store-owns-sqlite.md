# ADR-0001: FormID Record Store owns production SQLite behavior

- Status: Accepted
- Date: 2026-07-21

## Context

SQLite connection setup, GameRelease schema preparation, FormID persistence, and database maintenance previously spanned
the FormID Record Store and a shallow database service. That split let production and tests prepare databases through a
different seam from the one used for ingestion, distributed lifecycle rules across modules, and required duplicate
connections during Store opening.

The Processing Run boundary already depends on a small run-scoped Store interface and opener. Its lifecycle also needs
optimization failures to remain visible while failed or cancelled ingestion must not trigger maintenance during cleanup.

## Decision

`FormIdRecordStore.OpenAsync` is the sole production entry point for SQLite-backed FormID Record Store setup. It owns
connection-string construction, configures its single owned connection, prepares the selected GameRelease schema as one
transaction, creates temporary staging resources, and returns only when the Store is ready for immediate use.

The Store also owns persisted FormID operations and `OptimizeAsync`. Optimization remains an explicit successful-run
step that checkpoints the write-ahead log and asks SQLite to optimize. `DisposeAsync` performs cleanup only; it never
optimizes and must not replace the primary Processing Run exception.

The existing run-scoped Store interface and opener remain the Processing Run substitution seam. Production code must not
introduce another schema helper, database service, repository-wide SQLite abstraction, or test-only setup interface.
Tests open Stores through the production seam; separate raw SQLite connections are permitted for workload generation,
failure injection, and persisted-state inspection.

### Parent directory creation (2026-10-17, ADR-0010)

Ready-on-return opening also creates the database file's parent directory when it is missing. Previously the default
database path's directory was created by the module that computed the path, before the request was validated. The
Store is now the only production code that creates it, so a Dry Run or a run that Processing Run Admission refuses
creates nothing, and a path the user picked whose folder was later deleted opens rather than failing.

### FormID text file reading (2026-10-18)

The Store persists FormID text rows. It does not read FormID text files. Previously `ImportFormIdTextFileAsync` did
four jobs inside the Store:

- opened the file;
- parsed its pipe-delimited rows;
- counted records and Plugins;
- reported import progress.

None of that work involves SQLite, and it left the Store as the only home of a domain concept, the FormID text file. The
counter encoding it reported also had to be decoded the same way by the Processing Run and Processing Run Presentation
(ADR-0007).

That work moves to FormID Text Ingestion, the sibling of Plugin Ingestion.

- **The seam.** FormID Text Ingestion hands the Store a lazy stream of parsed rows through a text-row writer role that
  FormID Text Ingestion owns. This is the same shape as the Plugin write role.
- **What stays in the Store.** The Store consumes the stream once, stages it in its temporary table, and commits one
  transaction per Plugin. It clears staging when the stream or a commit fails. Every SQLite concern this ADR assigns to
  the Store stays here.
- **What is deleted.** `ImportFormIdTextFileAsync` and the public `FormIdStoreProgress` hierarchy are removed, with no
  forwarding members kept.

### Write-and-lifecycle-only Store surface (2027-01-01)

The FormID Record Store no longer exposes a read surface. Previously `FormIdRecordStore` carried `ReadRecordsAsync`,
`ReadPluginsWithEntriesAsync`, `FormIdStoredRecord`, and `FormIdRecordQuery` solely for test assertions. No production
caller reads back from the Store — a Processing Run consumes only the write and lifecycle session defined by
`IFormIdRecordStoreSession` — and tests that reopened `FormIdRecordStore` to inspect rows re-ran connection
configuration, schema preparation, and staging table creation as a side effect while verifying writes through the
Store's own read code.

- **The Store contract.** `FormIdRecordStore`'s non-private instance surface matches `IFormIdRecordStoreSession` 1:1
  (`WritePluginAsync`, explicit `IFormIdTextRowWriter.WriteTextRowsAsync`, `OptimizeAsync`, and `DisposeAsync`),
  alongside static `OpenAsync` and `internal static RunGuardedTransactionAsync<TResult>`.
- **What is deleted.** `ReadRecordsAsync`, `ReadPluginsWithEntriesAsync`, `FormIdStoredRecord`, `FormIdRecordQuery`,
  and the private `GetNullableString` reader helper are removed from Core, with no forwarding members kept.
- **Test persisted-state inspection.** Tests verify persisted rows, distinct Plugins, row counts, and SQLite schema,
  index, optimization-statistics, and journal-mode metadata through `FormIdDatabaseInspector` in
  `FormID Database Manager.Tests`. It opens a fresh unpooled `SqliteOpenMode.ReadOnly` connection per query and resolves
  Supported GameRelease table names through `SupportedGameReleases.ForRelease` (ADR-0003), without reopening
  `FormIdRecordStore` or leaking pooled file handles. Raw SQLite connections in tests remain strictly for write-side
  setup, failure injection, raw workloads, and concurrent timeout-lock testing.

## Consequences

- SQLite lifecycle and schema changes are localized to `FormIdRecordStore`.
- Store tests cover ready-on-return opening and write/optimization behavior through `FormIdRecordStore.OpenAsync` and
  verify persisted state independently through `FormIdDatabaseInspector`.
- Architecture verification pins production `Microsoft.Data.Sqlite` use to the Store, pins `FormIdRecordStore`'s
  non-private instance surface 1:1 to `IFormIdRecordStoreSession` plus static `OpenAsync` and
  `RunGuardedTransactionAsync`, and asserts in `CoreProjectBoundaryTests` that the retired query types
  (`FormIdStoredRecord` and `FormIdRecordQuery`) do not exist in Core — an explicit, narrow Store-boundary exception to
  ADR-0017's general rule against retired-type tombstones (#186).
- Processing Runs continue to observe explicit optimization success, failure, and cancellation semantics.
- Tests that need SQLite implementation access must remain inspection or workload clients rather than alternate setup owners.

> *Note (2027-01-01):* The test-only parameterless constructors `ProcessingRunExecutor()` and `PluginIngestion()` are
> retired (#192), leaving `UserWorkflow.Create` as the sole production composition site. `CoreProjectBoundaryTests`
> removes `ProcessingRun.cs` from the `new FormIdTextIngestion(` production-source allowlist so `UserWorkflow.cs` alone
> remains, and verifies `UserWorkflow.cs` is likewise the sole production caller constructing `ProcessingRunExecutor`
> and `PluginIngestion` alongside reflection pins on their constructor sets (ADR-0017).
