# ADR-0017: Core's public surface is the shell seam

- Status: Accepted
- Date: 2026-12-04

## Context

`FormID Database Manager.Core` exposes 31 `public` types and grants `InternalsVisibleTo` to
`FormID Database Manager.WinUI`. In practice, the WinUI shell uses only 7 of those public types (`UserWorkflow`,
`MainWindowViewModel`, `PluginListItem`, `IThreadDispatcher`, `IFileDialogService`, `FileDialogResult`, and
`FileDialogResultKind`), and relies on `InternalsVisibleTo` for only three leaks:

- four `internal` workflow commands on `UserWorkflow` (`SelectGameReleaseAsync`, `SelectDetectedDirectoryAsync`,
  `SetAdvancedMode` plus the `internal` `AdvancedMode` enum, and `SetPluginSelection`);
- seven `catch (Exception ex)` blocks in `MainWindow.xaml.cs` calling `internal` `MainWindowViewModel.AddMessage`
  with `internal` `MessageList.Error` and repeating `$"Unexpected error: {ex.Message}"`;
- `WinUiThreadDispatcher` wrapping Core's `internal` `QueuedThreadDispatcher` (a single-adapter wrapper around 5 lines
  of `DispatcherQueue.HasThreadAccess` and `TryEnqueue`, beside an unreferenced `ImmediateThreadDispatcher`).

Meanwhile, 24 Core pipeline and storage types (`FormIdRecordStore` and its record/query types, `IGameLoadOrders` and
its result hierarchy, `GameLoadOrders`, `ProcessingRunExecutor`, `ProcessingRunRequest`/`Outcome`/`Progress`,
`UnresolvableMasterException`, and `FormIdTextFileImportResult`) remain `public` with zero callers outside Core and
Tests. Because the compiler does not enforce the Core-to-WinUI seam, `WinUiPlatformServiceSourceTests` polices it
with drifting regex denylists (such as an 11-type collaborator list that already missed newer modules), and
`CoreProjectBoundaryTests` grew to 1,563 lines mixing live invariants with historical retired-name tombstones and
formatting-coupled text pins.

ADR-0013 and ADR-0014 left WinUI's `InternalsVisibleTo` access open as a separate question about the shell boundary.

## Decision

**Core's `public` surface *is* the Core-to-WinUI seam, enforced by the compiler.**

- **No `InternalsVisibleTo` for WinUI.** `FormID Database Manager.Core.csproj` removes
  `<InternalsVisibleTo Include="FormID Database Manager.WinUI" />` and keeps `InternalsVisibleTo` only for
  `FormID Database Manager.Tests`.
- **Closed 7-type public surface.** All 24 non-shell pipeline and storage types in Core become `internal`. Core's
  entire public surface is the exact 7 types a desktop shell needs:
  - `UserWorkflow` (composition root via `UserWorkflow.Create`, disposal, and shell commands);
  - `MainWindowViewModel` and `PluginListItem` (binding projections);
  - `IThreadDispatcher`, `IFileDialogService`, `FileDialogResult`, and `FileDialogResultKind` (platform adapters).

  `Mutagen.Bethesda.GameRelease` remains the only external domain type crossing public signatures.
- **Complete shell command set on `UserWorkflow`.**
  - `SelectGameReleaseAsync(GameRelease?)`, `SelectDetectedDirectoryAsync(string?)`, and
    `SetPluginSelection(long, string, bool)` become `public`.
  - `SetAdvancedMode` becomes `public void SetAdvancedMode(bool isEnabled)` and maps `bool` to `internal`
    `AdvancedMode` inside `UserWorkflow`, matching `MainWindowViewModel.AdvancedMode` (`bool`) and
    `SetPluginSelection(..., bool isSelected)` and removing the ternary conversion from `MainWindow.xaml.cs`.
- **Single unexpected-error entry on `UserWorkflow`.**
  - `MainWindowViewModel.AddMessage` and `MessageList` stay `internal` (ADR-0014).
  - `UserWorkflow` exposes `public void ReportUnexpectedError(Exception exception)`. It validates `exception` is
    non-null, returns silently if the workflow is already disposed (so a teardown race inside an `async void` event
    handler cannot throw out of `catch` and crash the process), and otherwise writes
    `$"Unexpected error: {exception.Message}"` to `MessageList.Error` on the ViewModel.
  - All 10 workflow event handlers in `MainWindow.xaml.cs` (the 7 existing `try/catch` handlers plus `SelectAll_Click`,
    `SelectNone_Click`, and `PluginCheckBox_Click`) route unexpected exceptions uniformly through
    `_userWorkflow.ReportUnexpectedError(ex)`.
- **Fold the single-adapter dispatcher into WinUI.**
  - `WinUiThreadDispatcher` implements `IThreadDispatcher` directly over `DispatcherQueue.HasThreadAccess` and
    `DispatcherQueue.TryEnqueue`, throwing `InvalidOperationException` with the same message when `TryEnqueue` rejects
    work.
  - `QueuedThreadDispatcher`, `QueuedThreadDispatcherTests`, and the unreferenced `ImmediateThreadDispatcher` are
    deleted. `UserWorkflowTests` switches its single queued-dispatcher test to `RecordingThreadDispatcher`.
- **Architecture tests guard live structural invariants, not retired tombstones.**
  - A reflection test pins Core's exact closed set of 7 `public` types and verifies Core grants `InternalsVisibleTo`
    only to `FormID Database Manager.Tests`, replacing the WinUI composition/collaborator regex denylists.
  - A whole-Core Mutagen sub-namespace allowlist replaces the narrow 3-file Mutagen denylist: only
    `EntryExtraction.cs`, `GameInstallationProbe.cs`, `GameLoadOrderEnvironment.cs`, `MutagenPluginReader.cs`, and
    `SupportedGameReleases.cs` may reference Mutagen sub-namespaces beyond `Mutagen.Bethesda` (`GameRelease`) or
    `Loqui`. A targeted 2-name check keeps `EntryExtraction` and `NestedCancellation` out of `PluginIngestion.cs`,
    `PluginIngestionContracts.cs`, and `IPluginReader.cs` (ADR-0015).
  - The closed `SourceStringLiterals` scanner extends across all 8 non-Presentation workflow/run/ingestion files
    (`ProcessingRunControl.cs`, `GameContext.cs`, `ProcessingRun.cs`, `FormIdTextIngestion.cs`,
    `ViewModelProcessingRunControlSink.cs`, `ViewModelGameContextSink.cs`, `ProcessingRunAdmission.cs`, and
    `UserWorkflow.cs` with its 4 explicit literals), replacing retired-sentence denylists while keeping the
    `catch (UnresolvableMasterException)` guard.
  - Historical retired-type/retired-sentence tombstones and formatting-coupled text pins (such as the
    brace-indentation scan on `UserWorkflow.Dispose`, local-variable/declaration-syntax greps, and retired Phase 3/5
    placeholder checks) are pruned, while live reflection guards and WinUI XAML/platform source checks remain.

## Considered options

- **Remove WinUI's `InternalsVisibleTo` but leave the 24 pipeline types `public` as a headless library API.** Rejected.
  No external consumer exists, and leaving `FormIdRecordStore`, `GameLoadOrders`, or `ProcessingRunExecutor` `public`
  would still let WinUI reach around `UserWorkflow.Create` unless policed by regex denylists. If a future CLI
  consumer ever needs direct pipeline entry points, widening specific contracts intentionally is straightforward.
- **Make `AdvancedMode` `public` instead of taking `bool` on `UserWorkflow.SetAdvancedMode`.** Rejected. The ViewModel
  already binds `AdvancedMode` as `bool`, `SetPluginSelection` already takes `bool`, and keeping the enum `internal`
  keeps the shell free of checkbox-to-enum translation.
- **Expose `AddMessage` or a `ReportUnexpectedError` method on `MainWindowViewModel`.** Rejected. ADR-0014 intentionally
  kept `AddMessage` `internal` so consumers cannot write Message Lists arbitrarily; routing shell errors through
  `UserWorkflow` keeps all shell-to-Core commands and error reporting on one façade.
- **Make `QueuedThreadDispatcher` `public` to preserve its runtime unit test.** Rejected. It exists for a single 5-line
  platform adapter; `Tests` cannot reference the Windows-targeted WinUI assembly anyway, so `WinUiPlatformServiceSourceTests`
  already carries the WinUI source check for the rejection throw.
- **Keep all historical retired-name and retired-sentence tombstones in `CoreProjectBoundaryTests`.** Rejected.
  Tombstones accumulate churn during refactors without preventing new classes of violations; closed allowlists
  (public types, Mutagen sub-namespaces, string literals) and compiler visibility prevent regressions structurally.

## Consequences

- WinUI cannot compile if it constructs `UserWorkflow` directly, references any Core collaborator (`GameContext`,
  `PluginList`, `ProcessingRunControl`, `ProcessingRunAdmission`, `FormIdRecordStore`, etc.), or writes to
  `MainWindowViewModel`'s internal projection or Message List methods.
- `ProcessingRunExecutorTests`, `ProcessingRunContractTests`, and `FormIdTextIngestionTests` update for the internal
  pipeline types (`UpdateMode` in the `[Theory]` signature passes enum names as strings, matching existing tests for
  internal enums).
- `WinUiThreadDispatcher.Post`'s queue-rejection throw is guarded by source inspection in
  `WinUiPlatformServiceSourceTests` rather than a runtime unit test on `QueuedThreadDispatcher`.
- ADR-0013 and ADR-0014's notes that WinUI keeps `InternalsVisibleTo` are superseded by this ADR; `AGENTS.md` updates
  its enforced-boundaries section accordingly.
- This ADR records the decision ahead of the change.
