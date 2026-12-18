# Research: Avalonia Stack, Fluent Theming, and Platform Control Parity for .NET 10

- **Ticket**: `evildarkarchon/FormID-Database-Manager#155` (Part of Wayfinder map `#154`)
- **Date**: 2026-12-18
- **Target Platforms**: Windows x64, Linux x64 (`.NET 10`, `FormID Database Manager.Core` remains UI-neutral on `CommunityToolkit.Mvvm` 8.4.2)
- **Scope**: Primary-source evaluation of Avalonia package versions, `FluentTheme` / `Fluent2Theme` vs. `FluentAvaloniaUI`, WinUI `InfoBar` parity, `IStorageProvider`, `Dispatcher.UIThread`, `AutomationProperties`, keyboard access keys, and theme brushes mapped directly to the current WinUI shell (`MainWindow.xaml`, `App.xaml`, `WinUiFileDialogService.cs`, `WinUiThreadDispatcher.cs`).

---

## Executive Summary & Recommendations

1. **Target Avalonia `12.2.2` (MIT, native `net10.0` TFM)**: Avalonia 12 dropped `.NET Framework` / `.NET Standard` and explicitly recommends `.NET 10`. `12.2.2` (published 2026-12-15) is the current stable release. `11.3.24` (published 2026-12-16) remains maintained on the 11.x branch (`net6.0`/`net8.0`/`netstandard2.0`), but starting a greenfield `.NET 10` shell on 12.2 avoids a future major-version upgrade and unlocks first-party `Avalonia.Themes.Fluent2` and Linux AT-SPI / XDG portal improvements.
2. **Prefer first-party Avalonia (`Avalonia.Themes.Fluent2` `12.2.2`, with `Avalonia.Themes.Fluent` `12.2.2` as fallback) + a lightweight custom `MessageBanner` control over `FluentAvaloniaUI` (`3.1.0`)**:
   - Avalonia `12.2.0` (2026-11-23) introduced first-party, MIT-licensed **`Avalonia.Themes.Fluent2`** as Avalonia's updated Fluent 2 theme. It defines **every WinUI 3 semantic brush** used by `MainWindow.xaml` and `App.xaml` (`ApplicationPageBackgroundThemeBrush`, `TextFillColorSecondaryBrush`, `CardBackgroundFillColorDefaultBrush`, `CardStrokeColorDefaultBrush`) **plus** WinUI 3 severity tokens (`SystemFillColorCritical*`, `SystemFillColorCaution*`, `SystemFillColorAttention*`) in both Light and Dark `ThemeDictionaries`.
   - `FluentAvaloniaUI` `3.1.0` (published 2026-08-22, no commits since) is a **full replacement theme** (not an add-on control pack), pulls in `Avalonia.Controls.ColorPicker`, `Avalonia.Controls.DataGrid`, WinRT COM interop, and custom Linux theme parsing solely to supply one control this app needs (`FAInfoBar`). Furthermore, its `FAInfoBar` sets `IsOpen = false` directly on close-button click (breaking `OneWay` bindings to read-only `Has*Messages` properties in `MainWindowViewModel`), and its `FAInfoBarAutomationPeer` open/close notification methods are unimplemented stubs.
3. **Plan explicit handling for three non-obvious platform divergences** in downstream `#154` decision tickets:
   - **`Dispatcher.UIThread.Post` silently aborts during/after shutdown** (returning `void`, never throwing), unlike `WinUiThreadDispatcher.Post` which throws `InvalidOperationException` when `DispatcherQueue.TryEnqueue` returns `false`.
   - **`DBusSystemDialog` (Linux `xdg-desktop-portal`) has edge cases**: folder picking requires portal `FileChooser` v3+ (`CanPickFolder => _version >= 3`, falling back to GTK/managed dialogs on older portals); `ShowFilePickerAsync`/`OpenFolderPickerAsync` index `x.Results["uris"]` without checking `response` or `TryGetValue`; `WellKnownFolder` has no `ComputerFolder`; and `IStorageItem.TryGetLocalPath()` can return `null` for non-`file://` URIs.
   - **Access keys differ for static vs. ViewModel-bound buttons**: static buttons use `_` mnemonics (`_Browse...`, `Select _Database`, etc.) via `AccessText` (`RecognizesAccessKey="True"`), whereas `ProcessFormIdsButton` binds `Content="{Binding ProcessButtonText}"` (UI-neutral Core text with no `_`) and should use `HotKey="Alt+P"` + `AutomationProperties.AccessKey="Alt+P"`.

---

## 1. Current Stable NuGet Versions, `.NET 10` Support, and Maintenance Status

All versions, publish timestamps, TFMs, licenses, and dependencies below were queried directly from the NuGet v3 API (`api.nuget.org`) and GitHub Releases API on **2026-12-18**.

| Package | Latest Stable | Published (UTC) | License | TFMs | Key Direct Dependencies (for `net10.0`) | Maintenance Status |
|---|---|---|---|---|---|---|
| `Avalonia` | **`12.2.2`** | 2026-12-15 | MIT | `net8.0`, `net10.0` | `Avalonia.BuildServices` 12.0.0, `Avalonia.Remote.Protocol` 12.2.2, `MicroCom.Runtime` 0.11.7 | Active primary release line (`12.0.0` Apr 2026 → `12.1.0` Jul 2026 → `12.2.0` Nov 2026 → `12.2.2` Dec 2026). |
| `Avalonia` (11.x) | `11.3.24` | 2026-12-16 | MIT | `net6.0`, `net8.0`, `netstandard2.0` | `Avalonia.BuildServices` 11.3.2, `Avalonia.Remote.Protocol` 11.3.24, `MicroCom.Runtime` 0.11.0 | Active maintenance branch for legacy 11.x consumers (no native `net10.0` TFM; runs on `.NET 10` via `net8.0` asset). |
| `Avalonia.Desktop` | **`12.2.2`** | 2026-12-15 | MIT | `net8.0`, `net10.0` | `Avalonia`, `Avalonia.Win32`, `Avalonia.X11`, `Avalonia.Native`, `Avalonia.Skia`, `Avalonia.HarfBuzz` (all 12.2.2) | Active. **Note**: Linux backend is `Avalonia.X11` (runs on X11 and XWayland); `Avalonia.Wayland` is *not* bundled in `Avalonia.Desktop`. |
| `Avalonia.Themes.Fluent` | **`12.2.2`** | 2026-12-15 | MIT | `net8.0`, `net10.0` | `Avalonia` 12.2.2 | Active, mature WinUI 2 / UWP-token Fluent theme. |
| `Avalonia.Themes.Fluent2` | **`12.2.2`** | 2026-12-15 | MIT | `net8.0`, `net10.0` | `Avalonia` 12.2.2 | **New in Avalonia 12.2.0** (2026-11-23, PR #21771: *"Add Fluent 2, an updated default theme"*). First-party WinUI 3 / Fluent 2 design-token theme. Actively receiving fixes in 12.2.1–12.2.2. |
| `Avalonia.Fonts.Inter` | **`12.2.2`** | 2026-12-15 | MIT | `net8.0`, `net10.0` | `Avalonia` 12.2.2 | Active. Referenced as `fonts:Inter#Inter, $Default` by both `FluentTheme` and `Fluent2Theme`. |
| `FluentAvaloniaUI` | **`3.1.0`** | 2026-08-22 | MIT | `net10.0` only | `Avalonia` ≥ 12.1.0, `Avalonia.Controls.ColorPicker` ≥ 12.1.0, `Avalonia.Controls.DataGrid` ≥ 12.1.0, `Avalonia.Skia` ≥ 12.1.0, `MicroCom.Runtime` ≥ 0.11.6 | Single-maintainer community library (`amwx/FluentAvalonia`, not archived, 43 open issues). Last commit & release: **2026-08-22** (targets Avalonia 12.1; not yet updated for 12.2). |

### Avalonia 11.3 vs. Avalonia 12.2 for `.NET 10`
- Per Avalonia's official **Breaking changes in Avalonia 12** guide (`docs.avaloniaui.net/docs/avalonia12-breaking-changes`, PR #19869), Avalonia 12 dropped `.NET Framework` and `.NET Standard`, supports `.NET 8+`, and **explicitly recommends `.NET 10`** — matching `FormID Database Manager.Core`'s `<TargetFramework>net10.0</TargetFramework>`.
- Avalonia 12 notable changes affecting a new shell:
  - **`Avalonia.Diagnostics` removed** (PR #20332): replaced by `AvaloniaUI.DiagnosticsSupport` (Avalonia Plus / Community Dev Tools) for optional debug-time inspection; not required at runtime.
  - **`IBinding` replaced by `BindingBase`**: affects only C# code-behind bindings, not AXAML `{Binding}` markup.
  - **Linux accessibility & portal improvements**: Avalonia 12 includes `Avalonia.FreeDesktop.AtSpi` fixes (e.g., PR #21072), access-key fixes when `KeySymbol` is null (PR #21077), `OpenFilePickerWithResultAsync` / `SaveFilePickerWithResultAsync`, and `Tmds.DBus.Protocol` race-condition fixes in `DBusSystemDialog` (PR #21472).
  - **Avalonia LTS policy**: Enterprise LTS backports are paid/private-feed (every major and every 4th minor); open-source users receive continuous fixes on the latest release branch (`12.2.x`).

---

## 2. WinUI `InfoBar` Parity: `FluentAvaloniaUI` vs. First-Party Avalonia Theme + Custom Banner

### What the Current WinUI Shell Actually Uses
Inspecting `FormID Database Manager.WinUI/MainWindow.xaml` (lines 325–376) and `FormID Database Manager.Core/ViewModels/MainWindowViewModel.cs`:
- The shell uses only standard desktop controls (`Window`, `Grid`, `StackPanel`, `Border`, `TextBlock`, `ComboBox`, `TextBox`, `Button`, `ListView`→`ListBox`, `CheckBox`, `ProgressBar`, `ItemsControl`) **plus** three WinUI `InfoBar` instances for the three Message Lists:
  - `ErrorMessagesInfoBar` (`Severity="Error"`, `Title="Errors"`, `IsOpen="{Binding HasErrorMessages, Mode=OneWay}"`, `IsClosable="True"`, `CornerRadius="4"`, inner `ItemsControl` bound to `ErrorMessages`).
  - `WarningMessagesInfoBar` (`Severity="Warning"`, `Title="Warnings"`, `IsOpen="{Binding HasWarningMessages, Mode=OneWay}"`, `IsClosable="True"`, inner `ItemsControl` bound to `WarningMessages`).
  - `InformationMessagesInfoBar` (`Severity="Informational"`, `Title="Information"`, `IsOpen="{Binding HasInformationMessages, Mode=OneWay}"`, `IsClosable="True"`, inner `ItemsControl` bound to `InformationMessages`).
- **Crucial ViewModel constraint (ADR-0014)**: `HasErrorMessages`, `HasWarningMessages`, and `HasInformationMessages` are **read-only** computed getters (`ErrorMessages.Count > 0`), and `ErrorMessages` / `WarningMessages` / `InformationMessages` are `ReadOnlyObservableCollection<string>`. Each run button press that starts a run clears all three lists (`ClearMessageLists()`), flipping `Has*Messages` to `false`, and then adds new messages, flipping `Has*Messages` back to `true`.

### Option A: `FluentAvaloniaUI` (`3.1.0`) — `FAInfoBar` + `FluentAvaloniaTheme`
Verified directly against `amwx/FluentAvalonia` `master` (`src/FluentAvalonia/UI/Controls/InfoBar/FAInfoBar.cs`, `FAInfoBar.properties.cs`, `FAInfoBarAutomationPeer.cs`, `InfoBarStyles.axaml`, `FluentAvaloniaTheme.axaml.cs`):

- **API mapping**: In v3, `InfoBar` was renamed to `FAInfoBar` (`xmlns:ui="clr-namespace:FluentAvalonia.UI.Controls;assembly=FluentAvalonia"`) and `InfoBarSeverity` to `FAInfoBarSeverity` (`Informational`, `Success`, `Warning`, `Error`). It inherits from `ContentControl`, so embedding an `<ItemsControl ItemsSource="{Binding ErrorMessages}" />` as direct content works out of the box, alongside `Title`, `Severity`, `IsOpen`, `IsClosable`, and `CornerRadius`.
- **Architectural and behavioral drawbacks**:
  1. **Full theme replacement, not an add-on**: `FluentAvaloniaTheme` replaces `FluentTheme`/`Fluent2Theme` completely (shipping its own `ControlTheme`s for every basic Avalonia control, an embedded `Symbols` font, Windows WinRT COM interop for accent/theme/font detection via `MicroCom`, and a custom `LinuxThemeResolver`).
  2. **Heavy transitive dependencies for one control**: `FluentAvaloniaUI` `3.1.0` unconditionally pulls in `Avalonia.Controls.ColorPicker` and `Avalonia.Controls.DataGrid` even though this app uses neither.
  3. **`OneWay` binding breakage on close-button click**: In `FAInfoBar.cs`, `OnCloseButtonClick` sets `IsOpen = false;` (`SetValue(IsOpenProperty, false)` at local priority) rather than `SetCurrentValue`. Because `MainWindowViewModel.Has*Messages` is read-only (requiring `Mode=OneWay`), clicking the close button writes a local value onto `IsOpen`; in Avalonia, setting a local value breaks or shadows a `OneWay` binding unless the view explicitly manages dismissal state separately or re-binds. (Note: even in WinUI, closing a `OneWay`-bound `InfoBar` decouples the visual state until the next `PropertyChanged` notification; in Avalonia, a local `SetValue` replaces a `OneWay` binding permanently until re-bound!)
  4. **Accessibility peer stubs**: `FAInfoBarAutomationPeer.RaiseOpenedEvent` and `RaiseClosedEvent` are empty methods commented `// Not sure how WinUI translates here`.
  5. **Maintenance / Avalonia 12.2 lag & Linux issues**: No commits since 2026-08-22 (pre-Avalonia 12.2); open issues include `#777` (`FluentAvaloniaTheme.Init()` runs before XAML property setters are resolved), `#778` (memory leak with `FAIconSource` + `DynamicResource`), and `#616` (vertical text alignment on Linux/macOS).

### Option B: First-Party Avalonia (`Fluent2Theme` or `FluentTheme`) + Custom `MessageBanner` Control
Avalonia itself does **not** ship an inline `InfoBar` control (`NotificationCard` and `WindowNotificationManager` in `Avalonia.Controls.Notifications` are floating toast popups, not inline collapsible banners).

However, building a dedicated ~120-line reusable `MessageBanner` (`UserControl` or templated `ContentControl`) in the Avalonia shell project gives full parity with zero third-party risk:

| Requirement | `FluentAvaloniaUI` (`FAInfoBar`) | First-Party `Fluent2Theme` + Custom `MessageBanner` | First-Party `FluentTheme` + Custom `MessageBanner` |
|---|---|---|---|
| Third-party UI dependencies | Yes (`FluentAvaloniaUI`, `ColorPicker`, `DataGrid`, WinRT COM interop) | **None** (100% first-party Avalonia `12.2.2`) | **None** (100% first-party Avalonia `12.2.2`) |
| Exact WinUI 3 severity palette (Light & Dark) | Built-in (`SystemFillColor*`) | **Built-in** (`SystemFillColorCriticalBackgroundBrush`, `SystemFillColorCautionBackgroundBrush`, `SystemFillColorAttentionBackgroundBrush`, plus foreground badge brushes) | Requires ~12 custom `Color`/`SolidColorBrush` entries in `App.axaml` `ThemeDictionaries` (`Default` / `Dark`) |
| Dismiss button (`IsClosable="True"`) with read-only `Has*Messages` | Broken if bound directly with `Mode=OneWay` (`IsOpen = false` overwrites binding) | **Clean by design**: control holds a separate `_isDismissed` flag reset whenever `HasMessages` transitions or the bound `ItemsSource` (`INotifyCollectionChanged`) receives new items, so `IsVisible` never overwrites the `OneWay` binding! | Same clean design |
| Inner `ItemsControl` wrapping content | Built-in (`ContentControl`) | Trivial (`ItemsSource` / `Content` slot with `TextBlock TextWrapping="Wrap"`) | Trivial |
| Screen-reader live announcement | `FAInfoBarAutomationPeer` open/close events are no-op stubs | Direct `AutomationProperties.LiveSetting` (`Assertive` for Errors, `Polite` for Warnings/Info), `AutomationId`, `Name`, plus explicit `AutomationProperties.Name="Close"` on dismiss button | Same |
| Risk / maturity | Single maintainer; lags Avalonia 12.2 | New in `12.2.0` (3 releases old — verify visual polish across Windows & Linux) | Battle-tested since Avalonia 11.0 (older WinUI 2 look) |

**Recommendation**: Use **first-party `Avalonia.Themes.Fluent2` `12.2.2`** with a small reusable `MessageBanner` control (falling back to `Avalonia.Themes.Fluent` `12.2.2` + custom `ThemeDictionaries` only if visual smoke testing on Windows/Linux uncovers any `Fluent2Theme` glitch). Reject `FluentAvaloniaUI` unless future scope expands to complex WinUI-only controls (`NavigationView`, `CommandBarFlyout`, `TeachingTip`, etc.), which map `#154` explicitly places out of scope.

---

## 3. Official `IStorageProvider` API & Cross-Platform Edge Cases

All behavior below is verified against `docs.avaloniaui.net/docs/services/storage/storage-provider` and the **`Avalonia 12.2.2` source code** (`Win32StorageProvider.cs`, `X11Window.cs`, `FallbackStorageProvider.cs`, `DBusSystemDialog.cs`, `GtkNativeFileDialogs.cs`, `BclStorageProvider.cs`, `StorageProviderExtensions.cs`, `StorageProviderHelpers.cs`).

### Access & Mapping to `WinUiFileDialogService.cs`
Obtain `IStorageProvider` from `window.StorageProvider` (inherited from `TopLevel.StorageProvider`, available once the `Window` exists — matching `MainWindow.xaml.cs`'s construction order).

| `IFileDialogService` Method | WinUI (`WinUiFileDialogService.cs`) | Avalonia `IStorageProvider` Equivalent | Key Behavioral Differences & Gotchas |
|---|---|---|---|
| `SelectGameDirectory()` | `FolderPicker` (`SuggestedStartLocation = ComputerFolder`, `CommitButtonText = "Select Folder"`) | `OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select Game Directory", AllowMultiple = false })` | 1. **`WellKnownFolder` has no `ComputerFolder`** — enum only has `Desktop`, `Documents`, `Downloads`, `Music`, `Pictures`, `Videos`. Leave `SuggestedStartLocation = null` (or resolve an existing directory via `TryGetFolderFromPathAsync`).<br>2. No `CommitButtonText` property.<br>3. Returns `IReadOnlyList<IStorageFolder>` (empty list on cancel). |
| `SelectDatabaseFile()` | `FileSavePicker` (`DefaultFileExtension = ".db"`, `SuggestedFileName = "FormIDs.db"`, `SuggestedStartLocation = DocumentsLibrary`, `FileTypeChoices = { "Database Files": [".db"] }`) | `SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Select Database File", SuggestedFileName = "FormIDs.db", DefaultExtension = "db", ShowOverwritePrompt = true, SuggestedStartLocation = await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Documents), FileTypeChoices = [new("Database Files") { Patterns = ["*.db"] }] })` | 1. **`DefaultExtension` format**: Win32 `IFileSaveDialog.SetDefaultExtension` expects **no leading dot** (`"db"`), whereas WinUI uses `".db"`. `StorageProviderHelpers.NameWithExtension` (used by Linux DBus/GTK) handles both, so `"db"` works cleanly on both Windows and Linux.<br>2. **`ShowOverwritePrompt` default diverges**: Win32 defaults to overwrite prompt **ON** (only disabled if `== false`); GTK defaults to **OFF** (`options.ShowOverwritePrompt ?? false`). Set `ShowOverwritePrompt = true` explicitly (or `false` if selecting an existing SQLite DB for Update Mode should not warn — worth deciding in the seam ticket!).<br>3. **`Patterns` uses globs** (`"*.db"`), not bare extensions (`".db"`).<br>4. Returns `IStorageFile?` (`null` on cancel). |
| `SelectFormIdListFile()` | `FileOpenPicker` (`SuggestedStartLocation = DocumentsLibrary`, `FileTypeFilter = { ".txt" }`) | `OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Select FormID List File", AllowMultiple = false, SuggestedStartLocation = await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Documents), FileTypeFilter = [new("Text Files") { Patterns = ["*.txt"] }] })` | 1. **`FilePickerFileType.Name` MUST be non-empty** — recent `xdg-desktop-portal` versions strictly validate filters and reject empty filter names with `InvalidArgument`.<br>2. **`Patterns` uses globs** (`"*.txt"`).<br>3. Returns `IReadOnlyList<IStorageFile>` (empty list on cancel). |

### Linux Storage Provider Fallback Chain & XDG Desktop Portal Edge Cases
In `src/Avalonia.X11/X11Window.cs`, Avalonia constructs a `FallbackStorageProvider` with three factories tried in order:
1. **`DBusSystemDialog`** (`org.freedesktop.portal.Desktop` / `org.freedesktop.portal.FileChooser`) — enabled by default via `X11PlatformOptions.UseDBusFilePicker = true`.
2. **`GtkSystemDialog`** (`GtkNativeFileDialogs` via GTK3 `gtk_file_chooser_dialog_new`) — used if D-Bus/portal is unavailable or cannot satisfy the capability check.
3. **`ManagedStorageProvider`** — pure Avalonia XAML file chooser window if neither portal nor GTK3 is available.

**Verified edge cases in Avalonia `12.2.2` (`DBusSystemDialog.cs`, `BclStorageProvider.cs`, `StorageProviderExtensions.cs`)**:
1. **Portal v3 gate for folder picking**: `DBusSystemDialog.CanPickFolder` is `_version >= 3`. On older Linux distros with `FileChooser` portal `< 3`, `FallbackStorageProvider` automatically skips `DBusSystemDialog` for `OpenFolderPickerAsync` and falls back to `GtkSystemDialog` (or `ManagedStorageProvider`), while still using `DBusSystemDialog` for file open/save.
2. **XDG Portal cancellation & error handling (`DBusSystemDialog.cs` lines 153–187, 219–225)**:
   - On `org.freedesktop.portal.Request::Response`, the spec defines `response = 0` (success), `1` (user cancelled), `2` (ended otherwise).
   - **Important source finding**: In Avalonia `12.2.2`, both `ShowFilePickerAsync` and `OpenFolderPickerAsync` directly execute `x.Results["uris"].GetArray<string>()` without checking `x.Response` or `TryGetValue("uris", ...)`. Portal backends that return an empty `results` dictionary on cancel (`response == 1` with no `"uris"` key) can fault the callback or throw `KeyNotFoundException`, and D-Bus disconnect/timeout/validation failures surface via `notification.IsCompletion` (`tsc.TrySetException(notification.Exception)`) or `InvalidOperationException` on unexpected request paths.
   - Meanwhile, on broken/unconfigured portal setups (e.g., minimal WMs without `xdg-desktop-portal-gtk`/`-kde`/`-gnome`), portal backends may immediately close with empty `uris`, appearing indistinguishable from cancellation.
   - **Implication for `AvaloniaFileDialogService`**: Wrap every picker call in `try/catch` (returning `FileDialogResult.Failure(ex.Message)` on exceptions, matching `WinUiFileDialogService`), check `CanPickFolder`/`CanOpen`/`CanSave` defensively, and test cancel/select on a real Linux desktop with `xdg-desktop-portal` during implementation.
3. **`TryGetLocalPath()` semantics (`StorageProviderExtensions.cs`)**:
   - Extension method on `IStorageItem` (`Avalonia.Platform.Storage`).
   - On desktop `BclStorageFile` / `BclStorageFolder` (which implement `IStorageItemWithFileSystemInfo`), it returns `FileSystemInfo.FullName` directly — avoiding `Uri` double-escaping issues for paths containing `#`, `%`, `[`, `]`, or spaces.
   - Otherwise, it calls `StorageProviderHelpers.TryGetPathFromFileUri(item.Path)`, returning `uri.LocalPath` only when `uri.IsAbsoluteUri && uri.Scheme == "file"`, and **`null` otherwise** (e.g., non-local virtual URIs).
   - **Implication**: Distinguish *no item returned* (`FileDialogResult.Cancelled()`) from *an item was returned, but `TryGetLocalPath()` is `null`/whitespace* (`FileDialogResult.Failure(...)`), rather than misreporting an unsupported non-local URI as user cancellation.
4. **WSL2 / portal directory-picker quirk**: `DBusSystemDialog.OpenFolderPickerAsync` filters returned URIs through `.Where(Directory.Exists)` (because some freedesktop portals allow picking a file in directory mode); if the user somehow selects a file, the list becomes empty and looks like cancellation.
5. **Windows (`Win32StorageProvider.cs`)**: Cancellation (`HRESULT.E_CANCELLED`) returns empty list / `null`; any other non-`S_OK` HRESULT throws `Win32Exception`.
6. **`TryGetWellKnownFolderAsync(WellKnownFolder.Documents)` side effect**: `BclStorageProvider.TryGetWellKnownFolderCore` calls `Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.Create)` and returns `null` if unavailable — safe to pass directly to `SuggestedStartLocation` (which accepts `null`).

---

## 4. `Dispatcher.UIThread` vs. WinUI `DispatcherQueue`

All behavior below is verified directly against `Avalonia 12.2.2` source (`src/Avalonia.Base/Threading/Dispatcher.cs`, `Dispatcher.Invoke.cs`, `Dispatcher.MainLoop.cs`, `Dispatcher.Queue.cs`, `src/Avalonia.Controls/ApplicationLifetimes/ClassicDesktopStyleApplicationLifetime.cs`) and compared with `FormID Database Manager.WinUI/Services/WinUiThreadDispatcher.cs`.

### API & Shutdown Comparison

| Aspect | WinUI (`WinUiThreadDispatcher.cs`) | Avalonia `12.2.2` (`Dispatcher.UIThread`) |
|---|---|---|
| Thread check | `_dispatcherQueue.HasThreadAccess` | `Dispatcher.UIThread.CheckAccess()` (`Thread.CurrentThread == _thread`). Exact semantic parity. |
| Fire-and-forget post | `bool TryEnqueue(DispatcherQueueHandler)` | `void Post(Action action, DispatcherPriority priority = default)` (default priority is `DispatcherPriority.Normal`/`Default`, value `0`). |
| Return signal on failure | Returns `false` when queue is shutting down/closed; `WinUiThreadDispatcher.Post` explicitly throws `InvalidOperationException`. | **Returns `void` and never throws on shutdown.** |
| What happens on main window close | Window closes → `DispatcherQueue` shuts down → subsequent `TryEnqueue` returns `false`. | `ClassicDesktopStyleApplicationLifetime.HandleWindowClosed` calls `TryShutdown()` → `DoShutdown(...)` closes windows, raises `Exit`, cancels `_cts`, and calls `Dispatcher.UIThread.InvokeShutdown()`. `StartShutdownImpl()` raises `ShutdownStarted`, sets `internal HasShutdownStarted = true`, exits frames, and `ShutdownImpl()` aborts all queued `DispatcherOperation`s, sets `private _hasShutdownFinished = true`, and raises `ShutdownFinished`. |
| Behavior of `Post(action)` during/after shutdown | Throws `InvalidOperationException` immediately. | Inside `Dispatcher.InvokeAsyncImpl`: checks `if (!cancellationToken.IsCancellationRequested && !_hasShutdownFinished && !Environment.HasShutdownStarted)`. Once `_hasShutdownFinished` is `true`, `Post` **silently marks the internal `DispatcherOperation` as `Aborted` and returns normally without throwing**. If `Post` races between `ShutdownStarted` and `ShutdownImpl`, the item is enqueued and then silently aborted in `ShutdownImpl`. |
| Public shutdown inspection API | `TryEnqueue` return value (`bool`) | `HasShutdownStarted` is `internal` and `_hasShutdownFinished` is `private`. Only the **`ShutdownStarted`** and **`ShutdownFinished`** events are `public` on `Dispatcher`. (`InvokeAsync(action)` returns a `DispatcherOperation` whose `.Status` is synchronously `DispatcherOperationStatus.Aborted` if enqueue failed, but `InvokeAsync` allocates a heavier operation and captures `ExecutionContext` unless suppressed.) |

### Impact on `FormID Database Manager`
- In `MainWindow.xaml.cs`, `Closed` calls `Dispose()` → `_userWorkflow.Dispose()`, which detaches `PluginListPresentationAdapter` first and cancels/disposes `ProcessingRunControl`. `MainWindowViewModel` also applies monotonic latest-state coalescing to `Workflow Activity` projections (`#60`).
- **Architectural choice to resolve in `#154`'s platform-service seam ticket**:
  1. **Option 1 (Match WinUI fail-fast throw)**: Track shutdown in `AvaloniaThreadDispatcher` via `Dispatcher.UIThread.ShutdownStarted` (and/or a `MarkClosing()` / `Window.Closed` hook, or checking `InvokeAsync` status), throwing `InvalidOperationException` on `Post` after shutdown starts. *Caution*: Any background thread that races with window close would observe an exception on `Post` (which is what WinUI does today).
  2. **Option 2 (Accept Avalonia's silent-abort on shutdown)**: Delegate `Post(action)` directly to `Dispatcher.UIThread.Post(action)` (validating `ArgumentNullException.ThrowIfNull(action)`), documenting that post-shutdown work is aborted without throwing (or guarding `MainWindow` teardown). Note that existing Core tests use `SynchronousThreadDispatcher` — check whether any tests assert `WinUiThreadDispatcher`'s throw contract before changing the `IThreadDispatcher` contract.

---

## 5. `AutomationProperties`, Keyboard Access Keys, and Light/Dark Theme Brushes

### 5.1 `AutomationProperties` Parity
Verified against `src/Avalonia.Controls/Automation/AutomationProperties.cs` (Avalonia `12.2.2`) and `docs.avaloniaui.net/docs/app-development/accessibility`:

| WinUI `MainWindow.xaml` Usage | Avalonia `12.2.2` Support | Migration Notes |
|---|---|---|
| `AutomationProperties.AutomationId="..."` | **Identical** (`string?`) | Drop-in equivalent. Exposed to Windows UI Automation and Linux AT-SPI (`Avalonia.FreeDesktop.AtSpi`). |
| `AutomationProperties.Name="..."` | **Identical** (`string?`) | Drop-in equivalent. |
| `AutomationProperties.HelpText="..."` | **Identical** (`string?`) | Drop-in equivalent. |
| `AutomationProperties.LabeledBy="{Binding ElementName=GameLabel}"` | **Supported** (`Control`) | Use Avalonia's compiled-binding-safe element syntax: `AutomationProperties.LabeledBy="{Binding #GameLabel}"` (works with `x:CompileBindings="True"`, whereas `ElementName` requires reflection binding or `ReflectionBinding`). |
| *(Enhancement for banners / progress)* | `AutomationProperties.LiveSetting` (`Polite` / `Assertive`) | Available natively in Avalonia 12 for dynamic `ProgressStatusTextBlock` and `MessageBanner` announcements. |
| `ToolTipService.ToolTip="..."` | `ToolTip.Tip="..."` | Avalonia uses `ToolTip.Tip` attached property (used on `SelectAllButton` and `SelectNoneButton`). |

### 5.2 Keyboard Access Keys (`_Browse` / `AccessText` vs. WinUI `AccessKey`)
Verified against `src/Avalonia.Controls/Primitives/AccessText.cs`, `src/Avalonia.Base/Input/AccessKeyHandler.cs`, `src/Avalonia.Themes.Fluent/Controls/Button.xaml`, and `src/Avalonia.Themes.Fluent2/Controls/Button.axaml` (`12.2.2`):

- **Avalonia does NOT have WinUI's `UIElement.AccessKey` input property.** (`AutomationProperties.AccessKey` exists in Avalonia, but is *purely assistive-technology metadata* — it does **not** bind keyboard input.)
- **How Avalonia access keys work**: Both `FluentTheme` and `Fluent2Theme` set `RecognizesAccessKey="True"` on `Button`'s `PART_ContentPresenter`. When `Button.Content` is a string with a single underscore (e.g., `"_Browse..."`), `ContentPresenter` renders an `AccessText` control that strips the `_`, underlines the mnemonic letter while `Alt` is held, and registers `Alt+<char>` with `TopLevel.AccessKeyHandler` on both Windows and Linux. (Literal underscores are escaped as `__`.)
- **Mapping every `AccessKey` in `MainWindow.xaml`**:
  - `BrowseDirectoryButton`: `AccessKey="B"`, `Content="Browse..."` → `Content="_Browse..."` (activates on `Alt+B`)
  - `SelectDatabaseButton`: `AccessKey="D"`, `Content="Select Database"` → `Content="Select _Database"` (activates on `Alt+D`)
  - `SelectListFileButton`: `AccessKey="L"`, `Content="Select List File"` → `Content="Select _List File"` (activates on `Alt+L`)
  - `SelectAllButton`: `AccessKey="A"`, `Content="Select All"` → `Content="Select _All"` (activates on `Alt+A`)
  - `SelectNoneButton`: `AccessKey="N"`, `Content="Select None"` → `Content="Select _None"` (activates on `Alt+N`)
  - **`ProcessFormIdsButton` (`AccessKey="P"`, `Content="{Binding ProcessButtonText, Mode=OneWay}"`) — SPECIAL CASE**:
    `MainWindowViewModel.ProcessButtonText` returns plain UI-neutral Core strings (`"Process FormIDs"` or `"Cancel Processing"`) with **no underscore**. Putting `_` into Core would violate UI-neutrality (ADR-0017). Instead, bind `HotKey="Alt+P"` and `AutomationProperties.AccessKey="Alt+P"` on `ProcessFormIdsButton` (which fires `Button.Click` / `Command` in both states without altering Core strings). Note: verify during prototyping that `HotKey="Alt+P"` does not conflict with `AccessKeyHandler` focus/Alt handling on Windows and Linux.

### 5.3 Light/Dark Theme Switching & Resource Brush Mapping
Verified against `Avalonia 12.2.2` `Fluent2TokenResources.axaml`, `BaseResources.xaml`, `BaseColorsPalette.xaml`, `Window.axaml`, and `docs.avaloniaui.net/docs/styling/style-best-practices`:

- **Replace `{ThemeResource ...}` with `{DynamicResource ...}`**: Avalonia has no `{ThemeResource}` markup extension. Always use `{DynamicResource ...}` for theme-dependent brushes/colors so live Light/Dark switching works; reserve `{StaticResource ...}` for invariant constants (margins, widths, converters).
- **OS theme following**: Set `RequestedThemeVariant="Default"` on `<Application>` in `App.axaml`. On Windows this follows Windows theme settings; on Linux Avalonia's `DBusPlatformSettings` reads `org.freedesktop.portal.Settings` (`color-scheme`) via XDG Desktop Portal.
- **Exact brush mapping for every theme brush in `MainWindow.xaml`, `App.xaml`, and the three message banners**:

| WinUI Resource Key (Current App) | Usage | `Avalonia.Themes.Fluent2` (`12.2.2`) | `Avalonia.Themes.Fluent` (`12.2.2`) | `FluentAvaloniaUI` (`3.1.0`) |
|---|---|---|---|---|
| `ApplicationPageBackgroundThemeBrush` | Root `Border` / `Window` background | **`ApplicationPageBackgroundThemeBrush`** *(exact match!)* or omit (already `Window` default via `SolidBackgroundFillColorBase`) | `SystemRegionBrush` (also `Window` default) | `ApplicationPageBackgroundThemeBrush` *(exact match)* |
| `TextFillColorSecondaryBrush` | Subtitle `TextBlock` | **`TextFillColorSecondaryBrush`** *(exact match!)* | `SystemControlPageTextBaseMediumBrush` (or `SystemControlDescriptionTextForegroundBrush`) | `TextFillColorSecondaryBrush` *(exact match)* |
| `CardBackgroundFillColorDefaultBrush` | `PluginListBorderStyle` background | **`CardBackgroundFillColorDefaultBrush`** *(exact match!)* | `SystemControlBackgroundChromeMediumLowBrush` (or custom `ThemeDictionaries`) | `CardBackgroundFillColorDefaultBrush` *(exact match)* |
| `CardStrokeColorDefaultBrush` | `PluginListBorderStyle` border | **`CardStrokeColorDefaultBrush`** *(exact match!)* | `SystemControlForegroundBaseLowBrush` (or custom `ThemeDictionaries`) | `CardStrokeColorDefaultBrush` *(exact match)* |
| `InfoBar` Error background / icon | `ErrorMessagesInfoBar` | **`SystemFillColorCriticalBackgroundBrush`** / **`SystemFillColorCriticalBrush`** | Custom `ThemeDictionaries` (`#FDE7E9`/`#C42B1C` Light; `#442726`/`#FF99A4` Dark) | Built into `FAInfoBar` |
| `InfoBar` Warning background / icon | `WarningMessagesInfoBar` | **`SystemFillColorCautionBackgroundBrush`** / **`SystemFillColorCautionBrush`** | Custom `ThemeDictionaries` (`#FFF4CE`/`#9D5D00` Light; `#433519`/`#FCE100` Dark) | Built into `FAInfoBar` |
| `InfoBar` Informational background / icon | `InformationMessagesInfoBar` | **`SystemFillColorAttentionBackgroundBrush`** (or `SystemFillColorSolidNeutralBackgroundBrush`) / **`SystemFillColorAttentionBrush`** | Custom `ThemeDictionaries` (`#F4F4F4`/`SystemAccentColor` Light; `#2E2E2E`/`SystemAccentColorLight2` Dark) | Built into `FAInfoBar` |

---

## 6. Newly Surfaced Risks & Fog for Map `#154`

1. **Linux `xdg-desktop-portal` cancellation quirk in Avalonia `12.2.2` (`DBusSystemDialog.cs`)**: Direct indexing `x.Results["uris"]` without checking `response` or `TryGetValue` may throw `KeyNotFoundException` on portal backends that omit `"uris"` on cancel (`response == 1`). Needs explicit testing on a Linux desktop (GNOME/KDE/XWayland) and defensive handling in `AvaloniaFileDialogService` (and check whether `X11PlatformOptions.UseDBusFilePicker` fallback behavior needs documenting).
2. **`Avalonia.Themes.Fluent2` maturity**: Shipped in `12.2.0` (2026-11-23, currently `12.2.2`). While it delivers exact WinUI 3 token parity with zero third-party dependencies, a focused prototype or visual verification on both Windows x64 and Linux x64 (Light & Dark) is advisable to verify `ComboBox`, `ListBox`, `CheckBox`, `TextBox`, `ProgressBar`, and focus-visible rings.
3. **`SaveFilePickerOptions.ShowOverwritePrompt` UX decision**: Win32 defaults overwrite confirmation to ON while GTK defaults to OFF; for `SelectDatabaseFile()`, the user may legitimately pick an *existing* SQLite `.db` file to update (especially with Update Mode). Setting `ShowOverwritePrompt` explicitly (and choosing `true` vs `false`) should be specified in the platform-service decision ticket.
4. **Avalonia `X11` vs. native `Wayland`**: `Avalonia.Desktop 12.2.2` bundles `Avalonia.X11` (running on Wayland compositors via XWayland), not `Avalonia.Wayland`. Confirm in `#154` whether X11/XWayland via `Avalonia.Desktop` satisfies the Linux x64 requirement (standard for Avalonia desktop apps today).
5. **`Dispatcher.UIThread` shutdown contract**: Because `Dispatcher.UIThread.Post` silently aborts post-shutdown rather than throwing like `WinUiThreadDispatcher.Post`, `#154`'s seam decision ticket should explicitly choose between mirroring WinUI's throw-on-shutdown behavior vs. documenting silent-abort-on-shutdown.
6. **`MessageBanner` dismissal vs. `MainWindowViewModel` read-only `Has*Messages`**: Because `HasErrorMessages` / `HasWarningMessages` / `HasInformationMessages` are read-only, the custom `MessageBanner` must reset its local dismissed state whenever new messages arrive or a new run clears and repopulates a list (without adding UI-dismissal state to Core).

---

## 7. Primary Sources Cited

- **NuGet v3 Flat Container & Registration APIs** (queried 2026-12-18):
  - `https://api.nuget.org/v3-flatcontainer/avalonia/12.2.2/avalonia.nuspec` & `.../11.3.24/avalonia.nuspec`
  - `https://api.nuget.org/v3-flatcontainer/avalonia.desktop/12.2.2/avalonia.desktop.nuspec`
  - `https://api.nuget.org/v3-flatcontainer/avalonia.themes.fluent/12.2.2/avalonia.themes.fluent.nuspec`
  - `https://api.nuget.org/v3-flatcontainer/avalonia.themes.fluent2/12.2.2/avalonia.themes.fluent2.nuspec`
  - `https://api.nuget.org/v3-flatcontainer/avalonia.fonts.inter/12.2.2/avalonia.fonts.inter.nuspec`
  - `https://api.nuget.org/v3-flatcontainer/fluentavaloniaui/3.1.0/fluentavaloniaui.nuspec` & `.../2.5.1/fluentavaloniaui.nuspec`
- **Avalonia Official Releases & Source (`AvaloniaUI/Avalonia`, tag `12.2.2`)**:
  - Releases: `https://github.com/AvaloniaUI/Avalonia/releases/tag/12.2.2`, `.../12.2.0`, `.../12.0.0`, `.../11.3.24`
  - Storage: `src/Avalonia.Base/Platform/Storage/StorageProviderExtensions.cs`, `FallbackStorageProvider.cs`, `WellKnownFolder.cs`, `FileIO/BclStorageProvider.cs`, `FileIO/StorageProviderHelpers.cs`; `src/Windows/Avalonia.Win32/Win32StorageProvider.cs`; `src/Avalonia.FreeDesktop/DBusSystemDialog.cs`, `DBusXml/org.freedesktop.portal.Request.xml`; `src/Avalonia.X11/X11Window.cs`, `NativeDialogs/GtkNativeFileDialogs.cs`
  - Threading & Shutdown: `src/Avalonia.Base/Threading/Dispatcher.cs`, `Dispatcher.Invoke.cs`, `Dispatcher.MainLoop.cs`, `Dispatcher.Queue.cs`; `src/Avalonia.Controls/ApplicationLifetimes/ClassicDesktopStyleApplicationLifetime.cs`
  - Accessibility & Access Keys: `src/Avalonia.Controls/Automation/AutomationProperties.cs`, `src/Avalonia.Controls/Primitives/AccessText.cs`, `src/Avalonia.Base/Input/AccessKeyHandler.cs`
  - Themes: `src/Avalonia.Themes.Fluent/FluentTheme.xaml`, `Accents/BaseColorsPalette.xaml`, `Accents/BaseResources.xaml`, `Controls/Button.xaml`, `Controls/Window.xaml`; `src/Avalonia.Themes.Fluent2/Fluent2Theme.axaml`, `Accents/Fluent2TokenResources.axaml`, `Controls/Button.axaml`, `Controls/Window.axaml`
- **Official Avalonia Documentation (`docs.avaloniaui.net`, via `avalonia-docs` MCP)**:
  - `https://docs.avaloniaui.net/docs/avalonia12-breaking-changes`
  - `https://docs.avaloniaui.net/docs/services/storage/storage-provider` & `.../api/avalonia/platform/storage/istorageprovider` & `.../filepickersaveoptions`
  - `https://docs.avaloniaui.net/docs/app-development/threading` (Threading model)
  - `https://docs.avaloniaui.net/docs/app-development/accessibility`
  - `https://docs.avaloniaui.net/docs/styling/style-best-practices` & Light/Dark theme switching guide
- **FluentAvalonia Source & Issues (`amwx/FluentAvalonia`, `master`)**:
  - `src/FluentAvalonia/FluentAvalonia.csproj`, `Styling/Core/FluentAvaloniaTheme.axaml`, `FluentAvaloniaTheme.axaml.cs`, `FluentAvaloniaTheme.windows.cs`, `Styling/StylesV2/Fluentv2Colors.axaml`, `Fluentv2.axaml`
  - `src/FluentAvalonia/UI/Controls/InfoBar/FAInfoBar.cs`, `FAInfoBar.properties.cs`, `FAInfoBarSeverity.cs`, `FAInfoBarAutomationPeer.cs`, `Styling/ControlThemes/FAControls/InfoBarStyles.axaml`
  - Open issues referenced: `amwx/FluentAvalonia#616`, `#777`, `#778`
- **Repository Files Inspected**:
  - `FormID Database Manager.Core/FormID Database Manager.Core.csproj`
  - `FormID Database Manager.Core/Services/IFileDialogService.cs`, `IThreadDispatcher.cs`
  - `FormID Database Manager.Core/ViewModels/MainWindowViewModel.cs`
  - `FormID Database Manager.WinUI/MainWindow.xaml`, `MainWindow.xaml.cs`, `App.xaml`
  - `FormID Database Manager.WinUI/Services/WinUiFileDialogService.cs`, `WinUiThreadDispatcher.cs`
