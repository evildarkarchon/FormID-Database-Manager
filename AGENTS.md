# AGENTS.md

Repository-specific instructions for coding agents. Use `README.md` for the product overview and normal usage.

## Before changing code

- Read `GLOSSARY.md` and the relevant files under `docs/adr/` before changing a domain area. Use the glossary's terms
  and call out any proposed conflict with an accepted ADR.
- For Mutagen APIs, consult `docs/mutagen/` first. Fall back to the read-only `Mutagen/` submodule only when those
  generated docs are insufficient; production references Mutagen through NuGet.

## Build and test

The solution uses `.slnx`, paths contain spaces, and the supported build host is Windows. Do not add
`EnableWindowsTargeting`; non-Windows solution builds are intentionally unsupported.

```powershell
# Match the CI build sequence.
dotnet build "FormID Database Manager.slnx"

# Run the non-performance Core test suite and the Avalonia headless test suite.
dotnet test "FormID Database Manager.Tests" --filter "Category!=ManualPerformance&Category!=PerformanceRegression&Category!=LoadTest&Category!=StressTest"
dotnet test "FormID Database Manager.Avalonia.Tests"
```

Use `FullyQualifiedName~TypeOrTestName` to focus a test run. The performance suites are opt-in through
`RUN_MANUAL_PERFORMANCE_TESTS=1`. `CS1998` is a build error in Core, Avalonia, Tests, and Avalonia.Tests.

## Enforced boundaries

Tests under `FormID Database Manager.Tests/Unit/Architecture/` inspect source text and reflection. Review them before
renaming Core members or changing project boundaries. In particular:

- Core's `public` surface is the compiler-enforced Core-to-shell seam (ADR-0017). Core grants `InternalsVisibleTo`
  strictly to the three test assemblies (`FormID Database Manager.Avalonia.Tests`, `FormID Database Manager.Tests`,
  and `FormID Database Manager.TestUtilities`) — never to the Avalonia desktop shell. Its exact closed set of 7 `public` types
  (`UserWorkflow`, `MainWindowViewModel`, `PluginListItem`, `IThreadDispatcher`, `IFileDialogService`,
  `FileDialogResult`, and `FileDialogResultKind`) is pinned by reflection and `.csproj` inspection, and
  `PluginListItem.Name` and `PluginListItem.IsSelected` use `internal set` so desktop shells can only read them
  (`MembershipVersion` remains `public long { get; init; }`). `FormID Database Manager.Avalonia` grants
  `InternalsVisibleTo` only to `FormID Database Manager.Avalonia.Tests`.
- Core must remain independent of Avalonia, WinUI (`Microsoft.WindowsAppSDK`, `Microsoft.UI`), WPF
  (`PresentationFramework`, `System.Windows`), and WinForms (`System.Windows.Forms`).
- `FormIdRecordStore.cs` is the only production source file that may reference `Microsoft.Data.Sqlite`. Reflection
  pins `FormIdRecordStore`'s non-private instance surface 1:1 to `IFormIdRecordStoreSession` (`WritePluginAsync`,
  explicit `IFormIdTextRowWriter.WriteTextRowsAsync`, `OptimizeAsync`, and `DisposeAsync`), pins its non-private
  static methods strictly to `OpenAsync` and `RunGuardedTransactionAsync`, and asserts `FormIdStoredRecord` and
  `FormIdRecordQuery` do not exist in Core (ADR-0001).
- `ProcessingRun` owns Store opening, optimization, and disposal; `PluginIngestion` owns load-order, Plugin reader, and
  Data-path adapters.
- Only 6 Core adapter files (`EntryExtraction.cs`, `GameInstallationProbe.cs`, `GameLoadOrderEnvironment.cs`,
  `MutagenPluginReader.cs`, `PluginReadFailureClassifier.cs`, and `SupportedGameReleases.cs`) may reference Mutagen
  sub-namespaces beyond `Mutagen.Bethesda` (`GameRelease`) or `Loqui` (ADR-0015, ADR-0017). Plugin Ingestion reads
  Plugins only through `IPluginReader`, keeping Mutagen record types, Mutagen exceptions, `EntryExtraction`,
  `PluginReadFailureClassifier`, and the Unresolvable Master classification behind the seam.
- `FormIdTextIngestion` owns reading, parsing, and counting a FormID text file, and the file's import progress. The
  Store persists only the rows it is handed through the text-row writer role (ADR-0001, ADR-0007).
- A closed string-literal scanner enforces that the 8 non-Presentation workflow, run, and ingestion files
  (`ProcessingRunControl.cs`, `GameContext.cs`, `ProcessingRun.cs`, `FormIdTextIngestion.cs`,
  `ViewModelProcessingRunControlSink.cs`, `ViewModelGameContextSink.cs`, `ProcessingRunAdmission.cs`, and
  `UserWorkflow.cs`) contain no unexpected non-exception string literals outside their explicit allowlists (ADR-0007,
  ADR-0010, ADR-0012, ADR-0013, ADR-0017). A run reports typed `ProcessingRunProgress` and returns a typed
  `ProcessingRunOutcome`; `ProcessingRunPresentation` renders both, along with refusals, failures, and the starting
  and cancellation-requested facts, and `UnresolvableMasterException` is not caught in `UserWorkflow.cs`,
  `ProcessingRunControl.cs`, or `ViewModelProcessingRunControlSink.cs`.
- `UserWorkflow.Create` is the only production composition. Production source scans pin `UserWorkflow.cs` as the sole
  production caller constructing `FormIdTextIngestion`, `ProcessingRunExecutor`, and `PluginIngestion`; the test-only
  parameterless constructors `ProcessingRunExecutor()` and `PluginIngestion()` are retired, with reflection pinning
  `ProcessingRunExecutor` to its single `internal` three-dependency constructor (`IPluginIngestion`,
  `IFormIdTextIngestion`, `IFormIdRecordStoreSessionOpener`) and `PluginIngestion` to its exact two `internal`
  constructors (`(IGameLoadOrders)` and `(IGameLoadOrders, IPluginReader)`) (ADR-0001, ADR-0015, ADR-0017, #192). The
  Avalonia desktop shell supplies the ViewModel, thread dispatcher, and file dialog adapter and constructs no Core
  collaborator. `UserWorkflow` exposes the complete shell command set (including `SetAdvancedMode(bool)`) and
  `ReportUnexpectedError(Exception)`, keeping `MessageList` and `MainWindowViewModel.AddMessage` `internal`
  (ADR-0014, ADR-0017). `UserWorkflow` owns the `PluginListPresentationAdapter`'s lifetime and detaches it first on
  dispose.
- `GameContext` owns Game Context state, its transitions, and the Plugin List Source built from it. `UserWorkflow`
  constructs it and forwards Game Context intents to it. `GameContext.cs` contains no user-facing wording and names no
  ViewModel: it reports each state and typed notice to an `IGameContextSink`, which has a sink adapter that
  `UserWorkflow` composes (ADR-0013, ADR-0014).
- `ProcessingRunControl` is the single owner of whether a Processing Run is active (ADR-0012). `UserWorkflow` constructs
  it, and it owns the executor. It reads no Game Context, Plugin List, or ViewModel.
- Projected `MainWindowViewModel` state, `FilteredPlugins`, `PluginListItem` (`Name`/`IsSelected`), and Message Lists
  are read-only to consumers; `MainWindowViewModel.Plugins` is `internal IReadOnlyList<PluginListItem>` so
  `FilteredPlugins` is the sole public read-only Plugin collection on Core's shell seam (ADR-0014, ADR-0017).
  `MainWindowViewModel`'s writable shell seam is pinned by reflection to the exact closed set of public-settable
  properties (`DryRun`, `PluginFilter`, and `UpdateMode`), while `DatabasePath` and `FormIdListPath` use
  `public get` / `internal set` (so desktop shells can only bind them one-way), `SelectedDetectedDirectory`
  (`private set`) projects exact ordinal membership in `DetectedDirectories` atomically inside
  `MainWindowViewModel` so desktop shells bind detected-directory dropdowns directly without code-behind matching,
  and the zero-caller `IsGameSelected` and `HasMultipleDirectories` flags are retired (#183, #184).

## Engineering conventions

- Marshal UI changes through `IThreadDispatcher`. Use `SynchronousThreadDispatcher` in tests.
- Keep `GameInstallations.CanonicalizeDataDirectory()` as the only production implementation of the game-root-or-Data
  rule (ADR-0002).
- Resolve Store table names only through the closed `SupportedGameReleases` table (ADR-0003).
- Processing Run Control decides each press of the run button:
  - starts the run Processing Run Admission admits, reports a refusal, or cancels the active run (ADR-0012);
  - takes the `ProcessingRunInputs` that `UserWorkflow` captured;
  - creates the run's cancellation token inside its gate the moment it admits the run, before reporting anything, so a
    cancel pressed during startup is never dropped;
  - reports rendered activity and messages to a sink, which has a sink adapter that `UserWorkflow` composes over the
    ViewModel; it calls the sink while holding its lock and suppresses further worker progress for a run once
    cancellation is requested (by Cancel or `Dispose()`), while `MainWindowViewModel` applies monotonic latest-state
    coalescing to Workflow Activity projections so queued off-thread posts cannot overwrite newer UI-thread writes
    (#60);
  - throws `ObjectDisposedException` for a press after disposal rather than rendering it.
- `ProcessingRunExecutor` executes one typed Processing Run request with the cancellation token Processing Run Control
  hands it, reports its transient progress, and returns how it ended. It holds no run state:
  - it has no cancellation slot, `Cancel()`, or `Dispose`;
  - cancellation of the token it was given is returned as a `CancelledRunOutcome`;
  - `UnresolvableMasterException` and unexpected internal failures propagate as exceptions rather than becoming
    outcomes (ADR-0007).

  Mutagen's `CreateFromBinaryOverlay` is synchronous and cannot be cancelled.
- Processing Run Admission decides, before a run exists, whether a button press starts one (ADR-0010). It is pure: a
  refusal is a typed `RunRejectionReason` that `ProcessingRunPresentation` renders, not an exception, and admission
  creates no directory. The Store creates the database's parent directory when it opens. The selected-Plugin request
  carries its `PluginListSource`, so canonicalization does not repeat downstream.
- A dry run returns a Processing Run Plan and opens no Store. A selected-Plugin dry run still reads the Data directory
  from the request's Plugin List Source, prepares the load order, and opens each Plugin's overlay, so it reports
  would-ingest and would-skip per Plugin rather than echoing the selection. A FormID text dry run reports the file's presence and size, and neither opens nor parses
  it — counting rows is what an import does.
- `ProcessingRunPresentation` is a pure renderer and writes nothing (ADR-0007, ADR-0012).
  - Processing Run Control keeps the run activity and its ordering lock.
  - The sink adapter that `UserWorkflow` composes performs every ViewModel write.
  - Do not move either into Presentation for symmetry with `PluginListPresentationAdapter`.
  - Test run wording only in `ProcessingRunPresentationTests`. Other tests compare against Presentation's output.
- `GameContextPresentation` is a pure renderer and writes nothing (ADR-0013). It renders each Game Context notice and
  chooses its message list; the Game Context sink adapter that `UserWorkflow` composes performs every ViewModel
  write. Test Game Context wording only in `GameContextPresentationTests`. `GameContextTests` record what the sink
  receives.
- Open databases through `FormIdRecordStore.OpenAsync`. In tests, verify persisted rows and SQLite metadata
  (tables, indexes, `sqlite_stat1` statistics, `PRAGMA journal_mode`) through `FormIdDatabaseInspector`
  (`FormID_Database_Manager.Tests.Helpers`, unpooled `SqliteOpenMode.ReadOnly`); use raw SQLite only for
  write-side schema setup, failure injection, raw workloads, or persistent timeout-bound concurrent reader tests.
- Tests must not depend on an installed game. Supply an in-memory `IGameInstallationProbe`.
- Drive `PluginList` discovery in tests through `ScriptedGameLoadOrders` (with `ScriptedDiscovery` and `HeldDiscovery`)
  in `FormID Database Manager.TestUtilities`, the single shared Game Load Order discovery test adapter across Core and
  Avalonia test suites; keep it immutable after construction, default to cooperative `ScriptedDiscovery.Held()`, and
  reserve `HeldIgnoringCancellation()` for tests specifically verifying non-cooperative late signals. Keep
  selected-Plugin preparation fakes (such as `RecordingPreparedGameLoadOrders`) separate for `PluginIngestion` tests.
- Name tests `MethodName_StateUnderTest_ExpectedBehavior`.
- Database, Integration, and Performance test collections in `FormID Database Manager.Tests` run without
  parallelization, and headless UI tests run non-parallel in `FormID Database Manager.Avalonia.Tests`
  (`DisableTestParallelization = true`); other tests may run in parallel.
- Follow `.editorconfig`. Do not normalize line endings or react to Git's LF/CRLF warning unless an actual tool or test
  fails because of exact line endings.

## Comments and documentation

- Preserve accurate comments. Remove or rewrite one only when its code is deleted or the comment became misleading,
  and mention that change in the handoff.
- Add concise WHY-comments for hidden constraints, race or cancellation handling, lifetime ownership, ordering, and
  workarounds. Explain intentionally empty `catch` or `finally` blocks.
- Add idiomatic doc comments to new or substantially rewritten methods. Trivial private helpers are exempt.

## Repository workflows

For issue, PRD, or triage work, follow `docs/agents/issue-tracker.md` and `docs/agents/triage-labels.md`. GitHub
Issues are the request surface; external pull requests are not. Existing `.scratch/<feature>/` files are historical
and were not migrated.
