# Research: `Avalonia.Headless.XUnit` and `CommunityToolkit.Mvvm` Compiled-Binding Patterns

- **Ticket**: `#157` (Map `#154`)
- **Date**: 2026-12-18
- **Target Runtime & Test Stack**: `.NET 10` (`net10.0`), `xunit.v3` `3.2.2`, `CommunityToolkit.Mvvm` `8.4.2`, Avalonia `12.2.2` (latest stable on NuGet)
- **Relevant ADRs & Repo Contracts**: ADR-0012 (`ProcessingRunControl`), ADR-0013 (`GameContext` sink), ADR-0014 (`MainWindowViewModel` read-only projections), ADR-0017 (Core's closed 7-type `public` surface and `InternalsVisibleTo` seam)

---

## Executive Summary

1. **Avalonia 12 (`12.2.2`) is required for `xunit.v3` compatibility.** `FormID Database Manager.Tests` targets `net10.0` and `xunit.v3 3.2.2`. `Avalonia.Headless.XUnit 11.x` (up to `11.3.24`) depends on xUnit v2 (`xunit.core 2.4.0`) and is incompatible. `Avalonia.Headless.XUnit 12.2.2` targets `net10.0` and depends on `xunit.v3.extensibility.core [3.2.2, 4.0.0)` — an exact match.
2. **Use a dedicated headless UI test project (e.g., `FormID Database Manager.Avalonia.Tests`) rather than mixing Avalonia into `FormID Database Manager.Tests`.** `HeadlessUnitTestSession` serializes all headless tests onto a single UI dispatcher thread, and Avalonia's own `Avalonia.Headless.XUnit` test assemblies set `[assembly: CollectionBehavior(DisableTestParallelization = true)]`. Isolating UI tests keeps `FormID Database Manager.Tests` free of Avalonia/HarfBuzz native dependencies and preserves parallel execution for Core unit tests.
3. **Zero display server is needed on `ubuntu-latest` CI.** With default `UseHeadlessDrawing = true`, `Avalonia.Headless 12.2.2` renders through its in-memory `HeadlessPlatformRenderInterface`, embedded `BareMinimum.ttf` (`HeadlessFontManagerStub`), and `Avalonia.HarfBuzz` (`HarfBuzzSharp.NativeAssets.Linux`) — requiring no X11, Wayland, Xvfb, `libfontconfig1`, or `Avalonia.Skia`.
4. **Headless tests replace most regex/source-text pins in `WinUiPlatformServiceSourceTests` with real runtime assertions**, covering XAML compilation, bindings, `IsVisible` collapse, `ComboBox`/`CheckBox`/`ListBox` behavior, keyboard Tab/Space/HotKey navigation, `AutomationProperties` + `AutomationPeer`, `AvaloniaThreadDispatcher`, and `Window.Close()` disposal. Only `IFileDialogService` (`IStorageProvider` defaults to `NoopStorageProvider` in headless), `IGameInstallationProbe`, and OS accessibility bridges stay mocked.
5. **Avalonia 12 simplifies `CommunityToolkit.Mvvm` + compiled bindings.** Compiled bindings (`<AvaloniaUseCompiledBindingsByDefault>`) default to `true` in Avalonia 12, and binding plugins were removed (eliminating the Avalonia 11 `DisableAvaloniaDataAnnotationValidation()` workaround).
6. **`OneWay` projected controls need explicit Avalonia guards.** Both `ToggleButton.IsCheckedProperty` and `SelectingItemsControl.SelectedItemProperty` default to `BindingMode.TwoWay` in Avalonia — `Mode=OneWay` must be explicit. For `CheckBox`, use `Click` (or `Command`) instead of `IsCheckedChanged`; for `ComboBox`, guard `SelectionChanged` against projection echoes; and for both, re-sync with `SetCurrentValue(...)` when the workflow refuses or ignores user intent.
7. **Key architectural fog uncovered**: `UserWorkflow.Create(...)` hardcodes `new GameInstallationProbe()`, while the 7-argument `UserWorkflow` constructor accepting an in-memory `IGameInstallationProbe` is `internal` and ADR-0017 restricts Core's `InternalsVisibleTo` to `FormID Database Manager.Tests` only. Headless `MainWindow` tests in a separate project will need an explicit decision on granting Core `InternalsVisibleTo` to the Avalonia test project (never to the Avalonia shell) so Game Context tests never touch real OS game installs.

---

## 1. `Avalonia.Headless.XUnit` Setup on `.NET 10`

### 1.1 Package Versions & xUnit v2 vs v3 Compatibility

Verified directly from NuGet v3 flat-container `.nuspec` manifests and `AvaloniaUI/Avalonia` release `12.2.2`:

| Package | Latest 11.x (`11.3.24`) | Latest 12.x (`12.2.2`) | Compatibility with Repo (`net10.0`, `xunit.v3 3.2.2`) |
|---|---|---|---|
| `Avalonia.Headless.XUnit` | `net6.0`, `net8.0`, `netstandard2.0`; depends on `xunit.core 2.4.0` (xUnit v2) & `Avalonia.Headless 11.3.24` | `net8.0`, **`net10.0`**; depends on **`xunit.v3.extensibility.core [3.2.2, 4.0.0)`** & `Avalonia.Headless 12.2.2` | **Only 12.x (`12.2.2`) is compatible.** Avalonia 12 migrated headless xUnit integration from v2 to v3 ([Avalonia PR #20372](https://github.com/AvaloniaUI/Avalonia/pull/20372)). |
| `Avalonia.Headless` | `11.3.24` | `12.2.2` (`net10.0`, `net8.0`); depends on `Avalonia 12.2.2`, `Avalonia.Fonts.Inter 12.2.2`, `Avalonia.HarfBuzz 12.2.2` | Exact version match with `Avalonia.Headless.XUnit` is required. |
| `Avalonia.HarfBuzz` | N/A (coupled to Skia in 11.x) | `12.2.2`; depends on `HarfBuzzSharp 8.3.1.3`, `HarfBuzzSharp.NativeAssets.Linux 8.3.1.3`, `HarfBuzzSharp.NativeAssets.WebAssembly 8.3.1.3` | Pulled transitively by `Avalonia.Headless`; satisfies Avalonia 12's separated text shaper ([Avalonia PR #19852](https://github.com/AvaloniaUI/Avalonia/pull/19852)). |
| `Avalonia.Themes.Fluent` | `11.3.24` | `12.2.2` | Required in headless tests so controls have templates, visual trees, and layout bounds. |

> **Version pinning rule**: `Avalonia`, `Avalonia.Themes.Fluent`, `Avalonia.Headless`, and `Avalonia.Headless.XUnit` must share the exact same version (`12.2.2`). Note also that `AvaloniaUI/Avalonia.Headless.Integrations` exists as a separate repo for future test-framework decoupling beyond 12.2, while `12.2.2` is still built and shipped directly from `AvaloniaUI/Avalonia@release/12.2.2`.

### 1.2 Assembly Attributes, Test Entry Point, and Isolation Levels

From `src/Headless/Avalonia.Headless/AvaloniaTestApplicationAttribute.cs`, `HeadlessUnitTestIsolationAttribute.cs`, `HeadlessUnitTestSession.cs`, and `src/Headless/Avalonia.Headless.XUnit/*.cs` (`release/12.2.2`):

```csharp
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerTest)]
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FormID_Database_Manager.Avalonia.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = true
            });
}
```

Key primary-source mechanics:

- **`[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]`**: Allowed once per test assembly. `HeadlessUnitTestSession.StartNew` accepts either a type with a static `BuildAvaloniaApp() -> AppBuilder` method or a type inheriting `Application`. If `WindowingSubsystemName != "Headless"`, it automatically calls `.UseHeadless(new AvaloniaHeadlessPlatformOptions())`; if `TextShapingSubsystemInitializer is null`, it automatically calls `.UseHarfBuzz()`.
- **`[AvaloniaFact]` and `[AvaloniaTheory]`**: Decorated with `[XunitTestCaseDiscoverer(typeof(AvaloniaFactDiscoverer))]` / `AvaloniaTheoryDiscoverer`. They create `AvaloniaTestCase` instances that dispatch execution through `HeadlessUnitTestSession.Dispatch(...)` onto the session's UI dispatcher thread, with an Avalonia `SynchronizationContext` installed so `await` continuations resume on the UI thread, and call `Dispatcher.UIThread.RunJobs()` before returning.
  - Because `AvaloniaTestRunner.Run` dispatches `XunitTestRunnerBase.Run(ctxt)` inside `session.Dispatch(...)`, **test class constructors, the test method body, and `IDisposable.Dispose()` all run on the Avalonia UI thread** (verified in `tests/Avalonia.Headless.UnitTests/InputTests.cs`).
- **`[assembly: AvaloniaTestFramework]` (optional alternative)**: Registers `AvaloniaTestFramework` as xUnit v3's `ITestFrameworkAttribute`. Its discoverer overrides `DiscovererTypeCache[typeof(FactAttribute)] = typeof(AvaloniaFactDiscoverer)` and `TheoryAttribute = AvaloniaTheoryDiscoverer`, so *every* plain `[Fact]`/`[Theory]` in that assembly runs on the headless UI thread — **and** `AvaloniaTestFrameworkExecutor.DisposeAsync()` explicitly disposes the assembly's `HeadlessUnitTestSession`.
  - **Subtlety**: When using `[AvaloniaFact]` *without* `[assembly: AvaloniaTestFramework]`, `AvaloniaTestCaseRunner` lazily creates `HeadlessUnitTestSession.GetOrStartForAssembly(...)` and nothing calls `DisposeAsync()` at assembly exit (its background `Task` on `TaskScheduler.Default` stays blocked on `BlockingCollection.Take` until the test host process terminates). Using `[assembly: AvaloniaTestFramework]` in a dedicated UI test assembly avoids that lingering session task.
- **`[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel)]`**:
  - **`PerTest` (default)**: Wraps each test in `AvaloniaLocator.EnterScope()`, resets `Dispatcher`, calls `_appBuilder.SetupUnsafe()`, and tears down `IToolTipService`, `FontManager`, `Dispatcher`, and the locator scope after each test. Complete isolation; slower per test.
  - **`PerAssembly`**: Initializes `Application.Current` once per assembly and only runs `Dispatcher.UIThread.RunJobs()` between tests. Faster for large UI suites, but tests must close every `Window` they open and avoid mutating global styles/resources/static state.

### 1.3 Running Inside `FormID Database Manager.Tests` vs. a Dedicated Test Project

| Dimension | Inside `FormID Database Manager.Tests` | Dedicated `FormID Database Manager.Avalonia.Tests` (Recommended) |
|---|---|---|
| **xUnit v3 coexistence** | Mechanically works with `[AvaloniaFact]`/`[AvaloniaTheory]` (must *not* add `[assembly: AvaloniaTestFramework]`, which would force all non-UI `[Fact]` tests onto the single UI thread). | Can use either `[AvaloniaFact]` or `[assembly: AvaloniaTestFramework]` (the latter cleanly disposes `HeadlessUnitTestSession` in `DisposeAsync`). |
| **Parallelization** | `HeadlessUnitTestSession` uses one `BlockingCollection` consumer thread per assembly, and `AvaloniaTestCase.Run` blocks the xUnit worker thread with `.GetAwaiter().GetResult()` to honor xUnit's concurrency throttle. Setting assembly-wide `DisableTestParallelization = true` would serialize all Core unit tests; omitting it requires manually tagging every headless test class with a shared non-parallel `[Collection]`. | Mirrors Avalonia's own `Avalonia.Headless.XUnit.PerTest.UnitTests` and `PerAssembly.UnitTests` (`[assembly: CollectionBehavior(DisableTestParallelization = true)]`), while leaving `FormID Database Manager.Tests` fully parallel for Core unit tests. |
| **Dependencies & build cost** | Pulls `FormID Database Manager.Avalonia`, `Avalonia`, `Avalonia.Themes.Fluent`, `Avalonia.Headless.XUnit`, `HarfBuzzSharp` native binaries, and Avalonia XAML compilation into every Core/DB/architecture test build. | Keeps `FormID Database Manager.Tests` completely Avalonia-free and fast to build/run. |
| **ADR-0017 seam & `IGameInstallationProbe`** | Already has Core `InternalsVisibleTo`, so it can construct `UserWorkflow` with an in-memory `IGameInstallationProbe` without modifying Core. | Does not need Core `InternalsVisibleTo` for pure projection/dialog tests, **but** needs Core `InternalsVisibleTo` (for the test project only — never the Avalonia shell) to construct `UserWorkflow` with an in-memory `IGameInstallationProbe` unless Core widens a factory seam (see §4 Risks/Fog). |

**Recommendation**: Use a dedicated **`FormID Database Manager.Avalonia.Tests`** project with `[assembly: CollectionBehavior(DisableTestParallelization = true)]` and `[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]` (plus `[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerTest)]` initially, switching to `PerAssembly` only if suite duration warrants it).

### 1.4 Running on Headless `ubuntu-latest` CI (No X11 / Wayland)

Verified from `Avalonia.Headless.csproj` / `.nuspec`, `AvaloniaHeadlessPlatform.cs`, `HeadlessPlatformStubs.cs`, and Avalonia's official `docs/deployment/docker.md` and `docs/testing/headless-xunit.md`:

- **No display server (`DISPLAY`, X11, Wayland, or `xvfb-run`) is required.** `AvaloniaHeadlessPlatform` registers in-memory `HeadlessWindowingPlatform`, `HeadlessPlatformRenderInterface`, `HeadlessFontManagerStub` (which loads the embedded `BareMinimum.ttf` resource), `HeadlessClipboardImplStub`, and `HeadlessCursorFactoryStub`.
- **No OS packages (`libx11-6`, `libice6`, `libsm6`, `libfontconfig1`, `xvfb`) are needed** when using default `UseHeadlessDrawing = true`.
- **`Avalonia.HarfBuzz 12.2.2`** transitively bundles `HarfBuzzSharp.NativeAssets.Linux 8.3.1.3`, so text shaping works out of the box on `ubuntu-latest` (`linux-x64`).
- **If pixel-capture visual tests are ever enabled** (`UseHeadlessDrawing = false` + `.UseSkia()`), `Avalonia.Skia` brings `SkiaSharp.NativeAssets.Linux`, which still runs purely in-memory without X11/Xvfb (though `UseHeadlessDrawing = true` is faster and sufficient for all behavioral, binding, layout-visibility, keyboard, and automation tests).
- **CI command on `ubuntu-latest`**: plain `dotnet test "FormID Database Manager.Avalonia.Tests"` — no wrapper script.

---

## 2. What `Avalonia.Headless` Can Test Directly on `MainWindow` vs. What Stays Mocked

### 2.1 Direct Headless Verification Matrix for `MainWindow`

Compared directly against the current `FormID Database Manager.WinUI/MainWindow.xaml` and the regex/source-text workarounds in `FormID Database Manager.Tests/Unit/Architecture/WinUiPlatformServiceSourceTests.cs`:

| Capability / Control | Testable in `Avalonia.Headless`? | Primary-Source API / Technique | Notes & Caveats |
|---|---|---|---|
| **XAML compilation & `MainWindow` instantiation** | **Yes** | `var window = new MainWindow(...); window.Show();` | Loads `FluentTheme`, applies templates, builds full visual tree. Replaces XAML existence checks. |
| **Compiled data bindings (`OneWay` & `TwoWay`)** | **Yes** | Assert control properties after ViewModel projections + `Dispatcher.UIThread.RunJobs()`; edit `TextBox` via `window.KeyTextInput(...)` and assert `ViewModel.PluginFilter` updates immediately. | Catches binding mode mistakes, missing `DataContext`, and broken `ReadOnlyObservableCollection<T>` updates at runtime. |
| **`IsVisible` collapse** | **Yes** | Assert `progressStatus.IsVisible == false`, `progressBar.IsVisible == false`, and `processButton.IsVisible == true` when idle; flip active run projection and re-assert. | Avalonia uses native `bool IsVisible` (`IsVisible="False"` removes from layout like WPF/WinUI `Visibility.Collapsed`), eliminating WinUI's `BooleanToVisibilityConverter` entirely. |
| **`ComboBox` selection (`GameComboBox`, `DirectoryComboBox`)** | **Yes** | Keyboard (`comboBox.Focus(); window.KeyPressQwerty(...)`), mouse click via `TranslatePoint(...)`, or opening dropdown (`comboBox.IsDropDownOpen = true; Dispatcher.UIThread.RunJobs();`) with default `OverlayPopups = true`; verify `SelectionChanged` triggers `UserWorkflow`, programmatic projections do *not* loop, and refused selections re-sync. | With `OverlayPopups = true` (default), dropdown popups render in the window's overlay layer, so `window.MouseDown`/`MouseUp` hit-tests directly. |
| **`CheckBox` toggles (`UpdateMode`, `DryRun`, `AdvancedMode`, per-plugin rows)** | **Yes** | Focus + `window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None)` + `KeyReleaseQwerty(...)`, or `window.MouseDown`/`MouseUp` at `checkBox.TranslatePoint(center, window)`. | Note Avalonia docs caution: `button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))` raises `Click` but does *not* execute `Button.Command` or `ToggleButton.Toggle()`. Always simulate real pointer or Space/Enter input (or invoke `ToggleButton.OnClick` path via input helpers) so both `Toggle()` and `Click`/`Command` are exercised. |
| **Button clicks & commands (`Browse`, `Select Database`, `Select List`, `Select All`, `Select None`, `Process FormIDs`)** | **Yes** | Pointer click via `TranslatePoint` + `window.MouseDown`/`MouseUp`, or keyboard `button.Focus()` + Space/Enter, or `HotKey` / `_` access key (`Alt+<key>`). | `HeadlessWindowExtensions` automatically calls `Dispatcher.UIThread.RunJobs()` and `AvaloniaHeadlessPlatform.ForceRenderTimerTick()` before and after each input call (up to 10 iterations until idle). |
| **`ListBox` virtualization & `FilteredPlugins`** | **Yes** | `ListBox` defaults to `VirtualizingStackPanel` (`ListBox.cs`). Populate 200+ `PluginListItem`s, `window.Show()`, `Dispatcher.UIThread.RunJobs()`, verify `listBox.ItemsPanelRoot is VirtualizingStackPanel`, realized container count `< itemCount`, `listBox.ContainerFromIndex(0)` contains the bound `CheckBox`, and typing into `PluginFilterTextBox` updates visible items while preserving surviving `PluginListItem` identity. | **Avalonia vs WinUI difference**: Avalonia's `SelectionMode` enum (`Single`, `Multiple`, `Toggle`, `AlwaysSelected`) has **no `SelectionMode.None`** (`SelectionMode.cs`). Decide whether `PluginList` uses `ListBox` (keeping default `VirtualizingStackPanel` + arrow-key navigation + `KeyboardNavigation.TabNavigation="Once"`, with row selection styled/neutralized) or a `ScrollViewer` + `ItemsControl` with explicit `VirtualizingStackPanel`. |
| **Keyboard focus, `TabIndex`, Space, and access keys** | **Yes** | `window.FocusManager?.GetFocusedElement()`, `window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None)`, `FocusManager.GetNextElement(...)` (Avalonia 12 replacement for `KeyboardNavigationHandler.GetNext`), Space on focused `CheckBox`/`Button`, `Alt+key` access keys. | Avalonia 12 triggers access keys by printed symbol (`PR #20662`) and exposes `FocusChangedEventArgs` (`PR #20859`). |
| **`AutomationProperties` & `AutomationPeer`** | **Yes** | Read attached properties (`AutomationProperties.GetAutomationId`, `GetName`, `GetHelpText`, `GetLabeledBy`) **and** create real peers via `ControlAutomationPeer.CreatePeerForElement(control)` to assert `peer.GetName()`, `peer.GetHelpText()`, `peer.GetAutomationId()`, `peer.GetLabeledBy()`, and `peer.GetAutomationControlType()`. | Verifies runtime `{Binding #GameLabel}` resolution for `LabeledBy` and per-item `{Binding Name}` on plugin checkboxes — far stronger than XML attribute grepping. |
| **Window closing & disposal** | **Yes** | Call `window.Close(); Dispatcher.UIThread.RunJobs();`. `HeadlessWindowImpl.Dispose()` invokes `Closed`, firing `Window.Closed` -> `MainWindow.Dispose()` -> `UserWorkflow.Dispose()`. Assert active run cancellation, idempotent second `Dispose()`, and `Closing` event handling if applicable. | Always call `window.Close()` in test teardown / `Dispose()` (especially under `PerAssembly` isolation). |
| **`AvaloniaThreadDispatcher` (`IThreadDispatcher`)** | **Yes** | Run directly on `Dispatcher.UIThread` in `[AvaloniaFact]` (both on-UI-thread `CheckAccess() == true` and off-thread `Task.Run(() => dispatcher.Post(...))` marshalling). | Replaces WinUI's regex-only check on `WinUiThreadDispatcher`. |

### 2.2 What Stays Mocked / Out of Scope for `Avalonia.Headless`

1. **`IFileDialogService` / `IStorageProvider` (OS file & folder pickers)**:
   - Verified in `HeadlessWindowImpl.TryGetFeature(Type)` (`release/12.2.2`): it implements **only** `IClipboard` and `IScreenImpl`, returning `null` for `IStorageProvider`.
   - Verified in `TopLevel.StorageProvider`: falls back to `AvaloniaLocator.Current.GetService<IStorageProviderFactory>()?.CreateProvider(this) ?? PlatformImpl?.TryGetFeature<IStorageProvider>() ?? new NoopStorageProvider()`.
   - Therefore, in `MainWindow` headless tests, **`IFileDialogService` stays mocked/faked** (matching Core's existing seam).
   - **Bonus testability over WinUI**: `AvaloniaFileDialogService` itself can take `IStorageProvider` (or read `TopLevel.StorageProvider` with a test `IStorageProviderFactory` registered in `AvaloniaLocator`), allowing true runtime unit tests of picker filters (`.db`, `.txt`), cancellation, and error mapping into `FileDialogResult`/`FileDialogResultKind` without opening OS dialogs.
2. **`IGameInstallationProbe` (OS game install discovery)**:
   - `GameInstallationProbe` queries Mutagen's `GameLocations.GetGameFolders(release)` (Windows registry / Steam / GOG paths on disk). Per `AGENTS.md`, tests must never depend on an installed game and must supply an in-memory `IGameInstallationProbe`.
3. **OS-level accessibility bridges & native window manager behavior**:
   - Headless tests verify `AutomationProperties` and Avalonia's managed `AutomationPeer` tree, not Windows UIA, Linux AT-SPI2/D-Bus, or macOS NSAccessibility IPC.
   - Native OS window chrome, multi-monitor DPI quirks, and GPU compositor rendering are outside default headless tests (though `window.SetRenderScaling(scale)` can test layout DPI scaling and `UseSkia()` + `CaptureRenderedFrame()` can test rendered pixels if desired).

---

## 3. Official Avalonia + `CommunityToolkit.Mvvm` Patterns

### 3.1 Compiled Bindings (`x:DataType` & `AvaloniaUseCompiledBindingsByDefault`)

Verified from `docs/data-binding/compiled-bindings.md` and `docs/avalonia12-breaking-changes.md`:

- **Enabled by default in Avalonia 12 (`PR #19712`)**: If `<AvaloniaUseCompiledBindingsByDefault>` is omitted in `.csproj`, it defaults to **`true`** in Avalonia 12 (it defaulted to `false` in Avalonia 11). Setting `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` explicitly documents intent and guards against drift.
- **No validation-plugin workaround needed in Avalonia 12 (`PR #20623`)**: Avalonia 12 removed configurable `BindingPlugins.DataValidators` and disabled the conflicting data-annotations plugin by default. The Avalonia 11 boilerplate `DisableAvaloniaDataAnnotationValidation()` in `App.axaml.cs` is obsolete and should **not** be added.
- **Scoping `x:DataType` for this repo's types**:
  - Root `Window`: `x:DataType="vm:MainWindowViewModel"` (or shell ViewModel wrapper — see §3.2).
  - Plugin list `DataTemplate`: `<DataTemplate x:DataType="models:PluginListItem">` — gives compile-time validation on `{Binding Name}` and `{Binding IsSelected, Mode=OneWay}`.
  - Message list `DataTemplate` (`ErrorMessages`, `WarningMessages`, `InformationMessages`): `<DataTemplate x:DataType="x:String">` — gives compile-time validation on `<TextBlock Text="{Binding}" />`.
  - Named-element accessibility labels: `AutomationProperties.LabeledBy="{Binding #GameLabel}"` (Avalonia's `#Name` syntax replaces WinUI's `{Binding ElementName=GameLabel}` and works cleanly under compiled bindings).
  - Ancestor `DataContext` lookup from inside a `DataTemplate`: Avalonia 11.3+ / 12 infers `DataContext` types automatically on `#Root.DataContext` and `$parent[Window].DataContext` when the ancestor declares `x:DataType`, so explicit `((vm:MainWindowViewModel)DataContext)` casts are rarely needed.
- **`ObservableObject`, `[ObservableProperty]`, and `ReadOnlyObservableCollection<T>`**:
  - Core's existing `MainWindowViewModel : ObservableObject` (with `[ObservableProperty]` editable inputs `DatabasePath`, `DryRun`, `FormIdListPath`, `PluginFilter`, `UpdateMode`, `private set` projected properties `SelectedGame`, `GameDirectory`, `AdvancedMode`, and `ReadOnlyObservableCollection<T>` properties `DetectedDirectories`, `Plugins`, `FilteredPlugins`, `ErrorMessages`, `WarningMessages`, `InformationMessages`) is 100% compatible with Avalonia 12 compiled bindings.
  - `ItemsSourceView` (`Avalonia.Controls/ItemsSourceView.cs`) subscribes to `INotifyCollectionChanged` directly, so `ReadOnlyObservableCollection<T>` works natively for `ComboBox.ItemsSource`, `ListBox.ItemsSource`, and `ItemsControl.ItemsSource` with no adapter.
  - **`TextBox.Text` live updates**: Avalonia's `TextBox.TextProperty` defaults to `BindingMode.TwoWay` and updates the source on every keystroke by default — WinUI's `UpdateSourceTrigger=PropertyChanged` is unnecessary (and does not exist with the same meaning for `TextBox` live typing).
  - **Compiled binding command-parameter difference**: When binding directly to a method (not `ICommand`), compiled bindings *cast* `CommandParameter` without type conversion and throw on mismatch; prefer typed `IRelayCommand<T>` or explicit event forwarding.

### 3.2 `IRelayCommand` / `IAsyncRelayCommand` vs. ADR-0014 & ADR-0017

Official Avalonia docs (`docs/how-to/mvvm-how-to.md`, `docs/input-interaction/commanding.md`) recommend `[RelayCommand]` (`IRelayCommand` / `IAsyncRelayCommand`) on ViewModels for button/checkbox/hotkey actions. However, in this repository:

- **ADR-0014** defines `MainWindowViewModel` (in `Core`) as a pure read-only projection + editable run inputs, with no dependency on `UserWorkflow` and no command properties.
- **ADR-0017** pins Core's exact closed 7-type `public` surface (`UserWorkflow`, `MainWindowViewModel`, `PluginListItem`, `IThreadDispatcher`, `IFileDialogService`, `FileDialogResult`, `FileDialogResultKind`), with all 10 shell commands + `ReportUnexpectedError(Exception)` living on `UserWorkflow`.

Two clean Avalonia wiring options respect both ADR-0014 and ADR-0017 without modifying Core:

1. **Option A — Bind `MainWindow.axaml` directly to `MainWindowViewModel` (`x:DataType="vm:MainWindowViewModel"`) + thin code-behind handlers (mirroring `WinUI/MainWindow.xaml.cs`)**:
   - Every `Button` and `CheckBox` uses `Click="..."` and every `ComboBox` uses `SelectionChanged="..."`, forwarding straight to `_userWorkflow` inside `try { ... } catch (Exception ex) { _userWorkflow.ReportUnexpectedError(ex); }`.
   - Zero extra wrapper layer; trivial 1:1 parity with ADR-0017; `HotKey` / `_` access keys on `Button` still trigger `Button.Click` automatically.
2. **Option B — Shell-local presentation adapter (e.g., `MainWindowShellViewModel` in `FormID Database Manager.Avalonia`)** wrapping `(MainWindowViewModel Projection, UserWorkflow Workflow)` with `[RelayCommand]`:
   - Buttons (`BrowseDirectoryCommand`, `SelectDatabaseCommand`, `SelectFormIdListCommand`, `SelectAllPluginsCommand`, `SelectNoPluginsCommand`, `ProcessFormIdsCommand`) and `CheckBox`es (`ToggleAdvancedModeCommand`, `TogglePluginSelectionCommand`) bind via `Command="{Binding ...}"` and `CommandParameter`.
   - **Two critical `CommunityToolkit.Mvvm` `AsyncRelayCommand` gotchas verified from `CommunityToolkit/dotnet` `AsyncRelayCommandOptions.cs`**:
     1. **`AllowConcurrentExecutions` defaults to `false` (`AsyncRelayCommandOptions.None`)**, which **automatically disables the bound `Button` while the async task is running**. For `ProcessFormIdsButton`, pressing the button while a run is active *cancels* the run (`ProcessingRunControl`, ADR-0012). Using `[RelayCommand]` without **`AllowConcurrentExecutions = true`** would disable "Cancel Processing" and completely break cancellation!
     2. **Exception routing**: With default `FlowExceptionsToTaskScheduler = false`, an unhandled exception inside an `AsyncRelayCommand` invoked via `ICommand.Execute` rethrows on the UI `SynchronizationContext` (crashing the process unless caught). Every `[RelayCommand]` method wrapping `_userWorkflow` must still wrap its body in `try { ... } catch (Exception ex) { _workflow.ReportUnexpectedError(ex); }`.
   - Even with Option B, Avalonia's `ComboBox` has **no `Command` property**, so `GameComboBox` and `DirectoryComboBox` still need either code-behind `SelectionChanged` handling or an attached behavior.

**Assessment**: Because `UserWorkflow` already owns all commands, error reporting, and concurrency gating (ADR-0012, ADR-0017), **Option A** (direct `x:DataType="vm:MainWindowViewModel"` + thin code-behind event forwarding) is simpler, avoids duplicating command wrappers around `UserWorkflow`, and sidesteps `AsyncRelayCommand` concurrency traps on `ProcessFormIdsAsync`. If commands are ever desired for `KeyBinding`s, Option B is viable provided `ProcessFormIdsCommand` sets `AllowConcurrentExecutions = true` and every command catches into `ReportUnexpectedError`.

### 3.3 Cleanly Handling `OneWay` Projected Controls Without Mutating Projected State or Feedback Loops

Verified directly against Avalonia `12.2.2` control source (`ToggleButton.cs`, `Button.cs`, `ComboBox.cs`, `SelectingItemsControl.cs`):

#### A. Both `ComboBox.SelectedItem` and `CheckBox.IsChecked` default to `BindingMode.TwoWay`

- `SelectingItemsControl.SelectedItemProperty` is registered with `defaultBindingMode: BindingMode.TwoWay`.
- `ToggleButton.IsCheckedProperty` is registered with `defaultBindingMode: BindingMode.TwoWay`.
- **Rule**: Every projected binding (`GameComboBox.SelectedItem`, `DirectoryComboBox.SelectedItem`, `AdvancedModeCheckBox.IsChecked`, and plugin `CheckBox.IsChecked`) **must explicitly specify `Mode=OneWay`**. Omitting `Mode=OneWay` on `PluginListItem.IsSelected` (which has a public `[ObservableProperty]` setter) would silently mutate projected state directly, bypassing `UserWorkflow.SetPluginSelection(...)`.

#### B. `ComboBox` (`GameComboBox` & `DirectoryComboBox`) — Avoiding `SelectionChanged` Feedback Loops & Refusal Drift

In Avalonia's `SelectingItemsControl`, `OnSelectionModelSelectionChanged` raises `SelectionChanged` for **every** selection change — both user interaction and programmatic updates from `OneWay` bindings or `ItemsSource` resets. Specifically, when `MainWindowViewModel.ApplyGameContextProjectionCore` runs:
1. `_detectedDirectories.Clear()` clears `DirectoryComboBox`'s `ItemsSource`, causing `SelectingItemsControl` to clear `SelectedItem` to `null` and fire `SelectionChanged`.
2. Adding the new directories and raising `PropertyChanged(nameof(GameDirectory))` updates `SelectedItem` via the `OneWay` binding, firing `SelectionChanged` *again* with the newly projected value.
3. Similarly, `BrowseGameDirectoryAsync` updating `SelectedGame` updates `GameComboBox.SelectedItem` via `OneWay` binding and fires `SelectionChanged`.

**Recommended Avalonia pattern (no feedback loop, no visual drift on refusal)**:

```csharp
private bool _isSyncingGameComboBox;
private bool _isSyncingDirectoryComboBox;

private async void GameComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
{
    if (_isSyncingGameComboBox || sender is not ComboBox comboBox)
        return;

    var requested = comboBox.SelectedItem as GameRelease?;

    // Ignore projection echoes: programmatic OneWay updates already match ViewModel.SelectedGame.
    if (requested == ViewModel.SelectedGame)
        return;

    try
    {
        await _userWorkflow.SelectGameReleaseAsync(requested);
    }
    catch (Exception ex)
    {
        _userWorkflow.ReportUnexpectedError(ex);
    }
    finally
    {
        // Re-sync if the workflow refused the pick or failed without changing ViewModel.SelectedGame.
        SyncProjectedSelection(comboBox, ViewModel.SelectedGame, ref _isSyncingGameComboBox);
    }
}

private async void DirectoryComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
{
    if (_isSyncingDirectoryComboBox || sender is not ComboBox comboBox)
        return;

    if (comboBox.SelectedItem is not string requested)
        return; // Ignore transient null during _detectedDirectories.Clear()

    // Ignore projection echoes when OneWay binding pushes ViewModel.GameDirectory.
    if (string.Equals(requested, ViewModel.GameDirectory, StringComparison.Ordinal))
        return;

    try
    {
        await _userWorkflow.SelectDetectedDirectoryAsync(requested);
    }
    catch (Exception ex)
    {
        _userWorkflow.ReportUnexpectedError(ex);
    }
    finally
    {
        // Re-sync if GameContext refused the directory and left ViewModel.GameDirectory unchanged.
        var projected = string.IsNullOrEmpty(ViewModel.GameDirectory) ? null : ViewModel.GameDirectory;
        SyncProjectedSelection(comboBox, projected, ref _isSyncingDirectoryComboBox);
    }
}

private static void SyncProjectedSelection(ComboBox comboBox, object? projectedValue, ref bool syncFlag)
{
    if (Equals(comboBox.SelectedItem, projectedValue))
        return;

    syncFlag = true;
    try
    {
        // SetCurrentValue updates the displayed selection without detaching the OneWay binding.
        comboBox.SetCurrentValue(SelectingItemsControl.SelectedItemProperty, projectedValue);
    }
    finally
    {
        syncFlag = false;
    }
}
```

Why this works cleanly in Avalonia:
- Comparing against `ViewModel.SelectedGame` / `ViewModel.GameDirectory` short-circuits all programmatic `OneWay` projection echoes without needing `PropertyChanged` interception flags on the ViewModel.
- Ignoring non-`string` (`null`) on `DirectoryComboBox` ignores the transient selection clear caused by `_detectedDirectories.Clear()`.
- `SetCurrentValue(SelectingItemsControl.SelectedItemProperty, projectedValue)` inside `finally` guarantees the control snaps back if `GameContext` refuses a selection (because a refused selection does not raise `PropertyChanged`, leaving the `ComboBox` visually pointing at the refused item otherwise), while keeping the `OneWay` binding intact.

#### C. `CheckBox` (`AdvancedModeCheckBox` & Per-Plugin `CheckBox`) — `Click` (Never `IsCheckedChanged`) + Refusal Re-Sync

Verified from `src/Avalonia.Controls/Primitives/ToggleButton.cs` (`release/12.2.2`):
- **`ToggleButton.IsCheckedChanged` fires on programmatic `OneWay` updates** (inside `OnPropertyChanged` whenever `IsCheckedProperty` changes). Note also that Avalonia 12 removed the obsolete `Checked`/`Unchecked`/`Indeterminate` events (`PR #20617`). **Never use `IsCheckedChanged` for user-intent forwarding.**
- **`Button.Click` (and `Button.Command`) fires ONLY inside `ToggleButton.OnClick()`** — i.e., exclusively on user pointer click or Space/Enter activation, never on programmatic `OneWay` binding updates.
- **Exact execution order in `ToggleButton.OnClick()`**:
  1. `Toggle()` computes `newValue` and calls `SetCurrentValue(IsCheckedProperty, newValue)`. Because it uses `SetCurrentValue` (not `SetValue`), the `Mode=OneWay` binding is **preserved**, and `checkBox.IsChecked` already holds the **user's requested boolean** when `Click` / `Command` executes.
  2. `base.OnClick()` raises `ClickEvent` and executes `Command`.
- **Refusal / stale-version drift guard**: If `_userWorkflow.SetPluginSelection(plugin.MembershipVersion, plugin.Name, requested)` ignores a stale membership version (or an error occurs), `plugin.IsSelected` does not change and raises no `PropertyChanged`, so the `CheckBox` would stay visually flipped unless re-synced:

```csharp
private void AdvancedModeCheckBox_Click(object? sender, RoutedEventArgs e)
{
    if (sender is not CheckBox checkBox)
        return;

    try
    {
        _userWorkflow.SetAdvancedMode(checkBox.IsChecked == true);
    }
    catch (Exception ex)
    {
        _userWorkflow.ReportUnexpectedError(ex);
    }
    finally
    {
        if (checkBox.IsChecked != ViewModel.AdvancedMode)
            checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, ViewModel.AdvancedMode);
    }
}

private void PluginCheckBox_Click(object? sender, RoutedEventArgs e)
{
    if (sender is not CheckBox { DataContext: PluginListItem plugin } checkBox)
        return;

    try
    {
        _userWorkflow.SetPluginSelection(
            plugin.MembershipVersion,
            plugin.Name,
            checkBox.IsChecked == true);
    }
    catch (Exception ex)
    {
        _userWorkflow.ReportUnexpectedError(ex);
    }
    finally
    {
        if (checkBox.IsChecked != plugin.IsSelected)
            checkBox.SetCurrentValue(ToggleButton.IsCheckedProperty, plugin.IsSelected);
    }
}
```

---

## 4. Newly Revealed Risks & Architectural Fog for Map `#154`

1. **Deterministic `IGameInstallationProbe` in headless `MainWindow` tests vs. ADR-0017**:
   - `AGENTS.md` mandates: *"Tests must not depend on an installed game. Supply an in-memory `IGameInstallationProbe`."*
   - Currently, `UserWorkflow.Create(MainWindowViewModel, IThreadDispatcher, IFileDialogService)` hardcodes `new GameInstallationProbe()`, while the 7-argument constructor accepting `GameInstallations` is `internal` and `CoreProjectBoundaryTests` pins Core's `InternalsVisibleTo` to `["FormID Database Manager.Tests"]` only (ADR-0017).
   - **Decision needed**: For `FormID Database Manager.Avalonia.Tests` to run deterministic end-to-end headless `MainWindow` tests (including `GameComboBox` and `DirectoryComboBox`) on developer Windows machines that have Bethesda games installed, either (a) extend Core's `InternalsVisibleTo` to include `FormID Database Manager.Avalonia.Tests` (still zero `InternalsVisibleTo` for any production shell, updating ADR-0017 + `CoreProjectBoundaryTests`) alongside an `internal MainWindow(MainWindowViewModel, UserWorkflow)` test constructor on the Avalonia shell, or (b) add a dedicated test-composition hook. Option (a) keeps Core's 7-type `public` surface completely unchanged.
2. **Avalonia `ListBox` has no `SelectionMode.None`**:
   - WinUI's `MainWindow.xaml` uses `<ListView SelectionMode="None">` so rows show only their `CheckBox` and never display row-selection highlight. Avalonia's `SelectionMode` flags enum only has `Single`, `Multiple`, `Toggle`, `AlwaysSelected`. The Avalonia shell design must choose between `ListBox` (virtualized + arrow-key navigation, suppressing selection visual/behavior) vs. `ScrollViewer` + `ItemsControl` with `VirtualizingStackPanel` (explicitly handling arrow-key navigation if needed for accessibility parity).
3. **`Avalonia.Headless.XUnit` locks the Avalonia major version to 12.x**:
   - Because `FormID Database Manager.Tests` is already on `xunit.v3 3.2.2`, choosing Avalonia 11.x would break `Avalonia.Headless.XUnit` integration (requiring downgrading xUnit to v2 or writing a custom v3 runner). Targeting Avalonia **`12.2.2`** avoids that entirely and also brings `.NET 10` first-class support, compiled bindings by default, and removal of the CommunityToolkit.Mvvm validation-plugin conflict.
4. **Refusal visual drift on `OneWay` `ComboBox` and `CheckBox`**:
   - WinUI's `MainWindow.xaml.cs` currently forwards `SelectionChanged` / `Click` without explicit `finally` re-sync when a pick is refused or stale. In Avalonia, because `ToggleButton.Toggle()` and `ComboBox` selection update the control's current value before the handler runs, failing to re-sync via `SetCurrentValue(...)` leaves controls visually out of sync with `MainWindowViewModel` whenever `GameContext` refuses a directory or `PluginList` ignores a stale `MembershipVersion`. Headless tests should explicitly cover refusal re-sync.

---

## 5. Primary Sources Cited

- **NuGet v3 Flat Container `.nuspec` manifests** (queried 2026-12-18):
  - `https://api.nuget.org/v3-flatcontainer/avalonia.headless.xunit/11.3.24/avalonia.headless.xunit.nuspec` (`xunit.core 2.4.0`, `net6.0`/`net8.0`/`netstandard2.0`)
  - `https://api.nuget.org/v3-flatcontainer/avalonia.headless.xunit/12.2.2/avalonia.headless.xunit.nuspec` (`xunit.v3.extensibility.core [3.2.2, 4.0.0)`, `net10.0`/`net8.0`)
  - `https://api.nuget.org/v3-flatcontainer/avalonia.headless/12.2.2/avalonia.headless.nuspec` (`Avalonia`, `Avalonia.Fonts.Inter`, `Avalonia.HarfBuzz`)
  - `https://api.nuget.org/v3-flatcontainer/avalonia.harfbuzz/12.2.2/avalonia.harfbuzz.nuspec` (`HarfBuzzSharp.NativeAssets.Linux 8.3.1.3`)
- **Avalonia Framework Source (`AvaloniaUI/Avalonia`, tag/branch `release/12.2.2`, commit `544998eebf83ef4682b3201b40118a5554f9a69d`)**:
  - `src/Headless/Avalonia.Headless.XUnit/`: `AvaloniaFact.cs`, `AvaloniaTheoryAttribute.cs`, `AvaloniaFactDiscoverer.cs`, `AvaloniaTheoryDiscoverer.cs`, `AvaloniaTestCase.cs`, `AvaloniaTestCaseRunner.cs`, `AvaloniaTestRunner.cs`, `AvaloniaTestFramework.cs`, `AvaloniaTestFrameworkAttribute.cs`, `AvaloniaTestFrameworkDiscoverer.cs`, `AvaloniaTestFrameworkExecutor.cs`
  - `src/Headless/Avalonia.Headless/`: `AvaloniaTestApplicationAttribute.cs`, `HeadlessUnitTestIsolationAttribute.cs`, `HeadlessUnitTestSession.cs`, `AvaloniaHeadlessPlatform.cs`, `HeadlessWindowImpl.cs`, `HeadlessWindowExtensions.cs`, `HeadlessPlatformStubs.cs`
  - `src/Avalonia.Controls/`: `TopLevel.cs`, `Button.cs`, `Primitives/ToggleButton.cs`, `ComboBox.cs`, `Primitives/SelectingItemsControl.cs`, `ListBox.cs`, `SelectionMode.cs`, `TextBox.cs`, `ItemsSourceView.cs`, `Automation/Peers/ControlAutomationPeer.cs`
  - `tests/Avalonia.Headless.XUnit.PerTest.UnitTests/AssemblyInfo.cs`, `tests/Avalonia.Headless.XUnit.PerAssembly.UnitTests/AssemblyInfo.cs`, `tests/Avalonia.Headless.UnitTests/` (`InputTests.cs`, `PopupTests.cs`, `ThreadingTests.cs`)
- **Official Avalonia Documentation (`AvaloniaUI/avalonia-docs`, `main` & `docs.avaloniaui.net`)**:
  - `docs/testing/headless-xunit.md` (`https://docs.avaloniaui.net/docs/testing/headless-xunit`)
  - `docs/testing/setting-up-the-headless-platform.md` (`https://docs.avaloniaui.net/docs/testing/setting-up-the-headless-platform`)
  - `docs/data-binding/compiled-bindings.md` (`https://docs.avaloniaui.net/docs/data-binding/compiled-bindings`)
  - `docs/data-binding/binding-to-commands.md` (`https://docs.avaloniaui.net/docs/data-binding/binding-to-commands`)
  - `docs/how-to/mvvm-how-to.md` (`https://docs.avaloniaui.net/docs/how-to/mvvm-how-to`)
  - `docs/app-development/accessibility.md` (`https://docs.avaloniaui.net/docs/app-development/accessibility`)
  - `docs/deployment/docker.md` (`https://docs.avaloniaui.net/docs/deployment/docker`)
  - `docs/avalonia12-breaking-changes.md` (`https://docs.avaloniaui.net/docs/avalonia12-breaking-changes` — PRs `#19712`, `#19852`, `#20372`, `#20617`, `#20623`, `#20662`, `#20859`)
- **`CommunityToolkit.Mvvm` Source (`CommunityToolkit/dotnet`, `main`)**:
  - `src/CommunityToolkit.Mvvm/Input/AsyncRelayCommandOptions.cs`
- **Repository Sources (`evildarkarchon/FormID-Database-Manager`)**:
  - `docs/adr/0017-core-public-surface-is-the-shell-seam.md`, `GLOSSARY.md`
  - `FormID Database Manager.Core/FormID Database Manager.Core.csproj`, `ViewModels/MainWindowViewModel.cs`, `Models/PluginListItem.cs`, `Services/UserWorkflow.cs`, `Services/GameInstallationProbe.cs`
  - `FormID Database Manager.WinUI/MainWindow.xaml`, `MainWindow.xaml.cs`
  - `FormID Database Manager.Tests/FormID Database Manager.Tests.csproj`, `Unit/Architecture/WinUiPlatformServiceSourceTests.cs`, `Unit/Architecture/CoreProjectBoundaryTests.cs`
