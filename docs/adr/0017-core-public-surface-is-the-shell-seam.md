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

  > *Amended (2026-12-17):* Generalized to zero `InternalsVisibleTo` for any production desktop shell (`WinUI` or
  > `Avalonia`); Core grants `InternalsVisibleTo` strictly to the three test assemblies
  > (`FormID Database Manager.Avalonia.Tests`, `FormID Database Manager.Tests`, `FormID Database Manager.TestUtilities`).
  > See the 2026-12-17 amendment below.
- **Closed 7-type public surface.** All 24 non-shell pipeline and storage types in Core become `internal`. Core's
  entire public surface is the exact 7 types a desktop shell needs:
  - `UserWorkflow` (composition root via `UserWorkflow.Create`, disposal, and shell commands);
  - `MainWindowViewModel` and `PluginListItem` (binding projections);
  - `IThreadDispatcher`, `IFileDialogService`, `FileDialogResult`, and `FileDialogResultKind` (platform adapters).

  `Mutagen.Bethesda.GameRelease` remains the only external domain type crossing public signatures.

  > *Amended (2026-12-17):* `PluginListItem.Name` and `PluginListItem.IsSelected` are tightened to `internal set`,
  > making `PluginListItem` consumer-read-only alongside `MainWindowViewModel`'s projected properties.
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

  > *Amended (2026-12-17):* `AvaloniaThreadDispatcher` implements `IThreadDispatcher` directly over
  > `Avalonia.Threading.Dispatcher` and adopts Avalonia's native post-shutdown silent-abort behavior on `Post(Action)`
  > instead of throwing. See the 2026-12-17 amendment below.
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

  > *Amended (2026-12-17):* `CoreProjectBoundaryTests` broadens Core UI-neutrality to Avalonia/WinUI/WPF/WinForms,
  > pins the three test-only `InternalsVisibleTo` assemblies and `PluginListItem`'s non-public setters, and discovers
  > production projects from `FormID Database Manager.slnx`; `WinUiPlatformServiceSourceTests` is replaced by live
  > headless/runtime tests plus `AvaloniaShellArchitectureTests` at WinUI cutover.

  > *Note (2027-01-01):* As an explicit, narrow Store-boundary exception recorded in ADR-0001 (#186),
  > `CoreProjectBoundaryTests` asserts that the retired `FormIdStoredRecord` and `FormIdRecordQuery` types do not exist
  > in Core alongside its live reflection pin on `FormIdRecordStore`'s surface.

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

## Amendment (2026-12-17): Framework-neutral shell seam for Avalonia migration

As the desktop shell migrates from `FormID Database Manager.WinUI` to `FormID Database Manager.Avalonia` (side-by-side
coexistence followed by a single-step WinUI cutover), the Core-to-shell seam stays unchanged in shape and generalizes
from WinUI-specific phrasing to a framework-neutral desktop shell contract:

- **Framework-neutral Core-to-shell seam & broadened UI-neutrality.** Neither `FormID Database Manager.WinUI` (during
  side-by-side coexistence) nor `FormID Database Manager.Avalonia` ever receives `InternalsVisibleTo` from Core.
  Core's exact closed set of 7 `public` types remains unchanged (`UserWorkflow`, `MainWindowViewModel`,
  `PluginListItem`, `IThreadDispatcher`, `IFileDialogService`, `FileDialogResult`, and `FileDialogResultKind`), and
  `CoreProjectBoundaryTests` guards Core's `.csproj`, `.cs` `using` directives, and compiled assembly references
  against **Avalonia, WinUI (`Microsoft.WindowsAppSDK`, `Microsoft.UI`), WPF (`PresentationFramework`,
  `System.Windows`), and WinForms (`System.Windows.Forms`)**.
- **Test-only `InternalsVisibleTo` allowlist.** Core grants `InternalsVisibleTo` strictly to the three test assemblies:
  `FormID Database Manager.Avalonia.Tests`, `FormID Database Manager.Tests`, and
  `FormID Database Manager.TestUtilities` (allowing shared workflow fakes such as `InMemoryGameInstallationProbe`,
  `ScriptedGameLoadOrders`, and `RecordingProcessingRunExecutor` to live in `TestUtilities`, and allowing headless UI
  tests to construct deterministic `UserWorkflow` instances and verify internal ViewModel projections without widening
  Core's `public` surface). `FormID Database Manager.Avalonia` grants `InternalsVisibleTo` only to
  `FormID Database Manager.Avalonia.Tests` for `internal MainWindow(MainWindowViewModel, UserWorkflow)`, keeping
  parameterless `public MainWindow()` as the sole production composition calling `UserWorkflow.Create(...)`.
- **Consumer-read-only `PluginListItem`.** `PluginListItem.Name` and `PluginListItem.IsSelected` are tightened from
  public `[ObservableProperty]` setters to `internal set` (using `SetProperty(...)` to preserve `INotifyPropertyChanged`
  and keeping `public long MembershipVersion { get; init; }`). Under Avalonia's compiled bindings
  (`AvaloniaUseCompiledBindingsByDefault=true`), this turns any accidental omission of `Mode=OneWay` on a per-plugin
  `CheckBox` into a compile-time error, matching `MainWindowViewModel`'s projected read-only contract (ADR-0014).
- **Avalonia-native `AvaloniaThreadDispatcher` post-shutdown semantics.** `AvaloniaThreadDispatcher(Dispatcher)`
  implements `IThreadDispatcher` directly over `Dispatcher.UIThread` (`CheckAccess()` and `Post(Action)` at default
  priority) and accepts Avalonia `12.2.2`'s native post-shutdown silent-abort on `Dispatcher.Post`, rather than
  subscribing to `Dispatcher.ShutdownStarted` or throwing `InvalidOperationException` as `WinUiThreadDispatcher` did on
  `DispatcherQueue.TryEnqueue` rejection. This is safe because `MainWindow.Closed` → `MainWindow.Dispose()` →
  `UserWorkflow.Dispose()` runs *before* `ClassicDesktopStyleApplicationLifetime` invokes
  `Dispatcher.UIThread.InvokeShutdown()`, detaching `PluginListPresentationAdapter` first, retiring `GameContext`, and
  cancelling `ProcessingRunControl` (suppressing further worker progress). Any late `ActivityProjectionChannel` post
  dropped after shutdown only affects the closing window's dead ViewModel and avoids spurious teardown exceptions or
  static `Dispatcher.UIThread.ShutdownStarted` leak risk.
- **Architecture-test evolution.** `CoreProjectBoundaryTests` pins the exact three test-only `InternalsVisibleTo`
  assemblies and `PluginListItem`'s non-public setters by reflection, and discovers production project directories from
  `FormID Database Manager.slnx` (excluding `*.Tests` and `*.TestUtilities`) so the SQLite, `PluginListSource.Create`,
  and `FormIdTextIngestion` ownership scans automatically cover both shells during coexistence and shrink cleanly to
  `Core` + `Avalonia` at cutover. `WinUiPlatformServiceSourceTests` is replaced by live headless/runtime tests in
  `FormID Database Manager.Avalonia.Tests` plus three lean source/reflection guards in `AvaloniaShellArchitectureTests`,
  and is deleted alongside `FormID Database Manager.WinUI` at cutover.
- This amendment records these seam updates ahead of the Avalonia migration implementation slices.

> *Note (2026-12-31):* `MainWindowViewModel.Plugins` is narrowed from `public ReadOnlyObservableCollection<PluginListItem>`
> to `internal IReadOnlyList<PluginListItem>` (backed by a plain `List<PluginListItem>.AsReadOnly()`) now that
> `MainWindowViewModel` owns Confirmed Plugin List projection behind `internal ApplyPluginProjection(ConfirmedPluginList?)`
> (#179). `MainWindowViewModel.FilteredPlugins` (`public ReadOnlyObservableCollection<PluginListItem>`) remains the
> sole public read-only Plugin collection exposed to desktop shells, and `CoreProjectBoundaryTests` pins both shapes
> by reflection.

> *Note (2027-01-01):* `MainWindowViewModel`'s writable shell seam is pinned by reflection in
> `CoreProjectBoundaryTests` (#183, #184): `DryRun`, `PluginFilter`, and `UpdateMode` are its exact closed set of
> public-settable properties; `DatabasePath` and `FormIdListPath` are narrowed to `public get` / `internal set`
> (matching `PluginListItem` so desktop shells can only bind them one-way while `UserWorkflow`,
> `ViewModelProcessingRunControlSink`, and test assemblies continue writing them through `InternalsVisibleTo`);
> consumer-read-only `SelectedDetectedDirectory` (`private set`, pinned alongside the other projected properties) is
> derived atomically inside `MainWindowViewModel` via exact ordinal membership in `DetectedDirectories` so desktop
> shells bind detected-directory dropdowns directly without code-behind matching; and the zero-caller public flags
> `IsGameSelected` and `HasMultipleDirectories` (together with the unreachable `_detectedDirectories.CollectionChanged`
> listener and projection-guard field) are retired.

> *Note (2027-01-01):* The zero-production-caller parameterless constructors `ProcessingRunExecutor()` and
> `PluginIngestion()` are retired (#192), eliminating the `ProcessingRun.cs` allowlist exception in
> `CoreProjectBoundaryTests` so `UserWorkflow.cs` (`UserWorkflow.Create`) is pinned as the sole production caller
> constructing `FormIdTextIngestion`, `ProcessingRunExecutor`, and `PluginIngestion` (ADR-0001). Reflection pins
> `ProcessingRunExecutor` to its single `internal` three-dependency constructor
> (`IPluginIngestion`, `IFormIdTextIngestion`, `IFormIdRecordStoreSessionOpener`) in `CoreProjectBoundaryTests` and
> `PluginIngestion` to its exact two `internal` constructors (`(IGameLoadOrders)` and
> `(IGameLoadOrders, IPluginReader)`) in `GameLoadOrdersArchitectureTests`.
