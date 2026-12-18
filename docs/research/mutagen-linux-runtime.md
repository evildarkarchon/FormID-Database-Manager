# Mutagen 0.53.1 & Core Linux x64 Runtime Research

- **Ticket**: #156 (Map #154)
- **Date**: 2026-12-18
- **Scope**: Primary-source audit of `Mutagen.Bethesda` 0.53.1 (plus transitive `GameFinder` 4.4.0, `Noggog.CSharpExt` 4.1.0, `SQLitePCLRaw` 2.1.11), `.NET 10`, and `FormID Database Manager.Core` / `Tests` behavior on Linux x64.

---

## Primary Sources & Version Alignment

| Dependency / Source | Production Version | Verified Primary Source |
|---|---|---|
| `Mutagen.Bethesda` (Core, Kernel, Skyrim, Fallout4, Oblivion, Starfield) | `0.53.1` (`FormID Database Manager.Core/FormID Database Manager.Core.csproj:12`) | Local read-only `Mutagen/` submodule at commit `bdbb6ff6faad3b4c3b0689e98e889ecd205068c8` (`tag: 0.53.1`, 2026-02-04) — **exact 1:1 match** with NuGet `0.53.1`. |
| `GameFinder.StoreHandlers.Steam` (+ `Common`, `RegistryUtils`, `GOG`, `Xbox`, `Wine`) | `4.4.0` (resolved in `FormID Database Manager.Core/obj/project.assets.json`) | `erri120/GameFinder` commit `bb462fbf9babae29375e29ec6833d8b595b3ab27` (pinned in `gamefinder.storehandlers.steam.4.4.0.nuspec:13`) & NuGet cache `docs/README.md`. |
| `Noggog.CSharpExt` | `4.1.0` (`project.assets.json`) | `Noggog/CSharpExt` commit `de16c021f62802746a4ebb7a51a2cde676fb37d7` (pinned in `noggog.csharpext.4.1.0.nuspec:8`). |
| `Microsoft.Data.Sqlite` / `SQLitePCLRaw.bundle_e_sqlite3` | `10.0.10` / `2.1.11` (`Core.csproj:11`, `project.assets.json`) | Local NuGet cache `sqlitepclraw.lib.e_sqlite3/2.1.11/runtimes/`. |
| `.NET 10` `Environment.GetFolderPath` | `net10.0` (`Core.csproj:4`) | `dotnet/runtime` `release/10.0` `src/libraries/System.Private.CoreLib/src/System/Environment.GetFolderPathCore.Unix.cs`. |

---

## Executive Summary

Running `FormID Database Manager.Core` as currently written on Linux x64 hits **two hard runtime blockers inside Mutagen 0.53.1** (both caused by Mutagen reading the Windows-only `LocalAppData` environment variable), **significant case-sensitivity gaps** across Data-directory resolution, Plugin file observation, and `.STRINGS`/archive lookup, and a **subtle `.NET 10` `LocalApplicationData` edge case** on minimal Linux environments. By contrast, Steam game folder discovery, SQLite (`libe_sqlite3.so`), Windows-1252 string encodings, and in-memory `ModKey` master lookups work cleanly on Linux.

| Area | Linux x64 Status Today | Severity |
|---|---|---|
| Steam Game Installation lookup (`GameLocations.GetGameFolders`) | **Works for Steam** (native, Flatpak, Snap, multi-library); GOG/Xbox/Registry/Wine return empty without throwing | Partial (expected; Browse covers rest) |
| Game Load Order discovery (`LoadOrder.GetLoadOrderListings` 3-arg) | **CRASHES (`InvalidOperationException`)** on every Supported GameRelease when `LocalAppData` env var is unset | **Critical Blocker #1** |
| Localized Plugin `Name` reading (`CreateFromBinaryOverlay` + `.bsa`/`.ba2` present) | **CRASHES (`InvalidOperationException` -> `UnrecognizedPluginReadFailureException`)** on first localized record when `LocalAppData` env var is unset | **Critical Blocker #2** |
| Proton / Wine `Plugins.txt` discovery | **Not implemented in Mutagen**; without located `Plugins.txt`, Mutagen discovers zero non-implicit/non-CC user Plugins | **High (Design Decision Required)** |
| Linux case sensitivity (`Data` vs `data`, `.ESP` vs `.esp`, mixed-case Plugins, `Strings/` & `.strings`) | **Broken** in `GameInstallations`, `GameLoadOrderEnvironment`, and Mutagen's `ModKey.ToString()` / `ImplicitListingsProvider` / `StringsFolderLookupFactory` / `GetApplicableArchivePaths` | **High (Design Decision Required)** |
| `Environment.SpecialFolder.LocalApplicationData` default DB root | Works when `$XDG_DATA_HOME` / `~/.local/share` exists; **returns empty string** under default `SpecialFolderOption.None` if directory doesn't exist yet | Medium (Easy fix: `DoNotVerify`) |
| `Microsoft.Data.Sqlite` / `SQLitePCLRaw` & `FormIdRecordStore` | **Works natively** (`linux-x64/native/libe_sqlite3.so` bundled; `COLLATE NOCASE` OS-independent) | Clean |
| Mutagen CodePage 1252 / encodings | **Works natively** (`CodePagesEncodingProvider.Instance` used directly) | Clean |
| Existing test suite on Linux x64 | **Fails on Linux** in `GameInstallationsTests`, `GameContextTests`, and WinUI architecture tests; `InMemoryGameInstallationProbe` masks case-sensitivity bugs | Medium (Test updates needed) |

---

## 1. Game Detection & Location on Linux

### 1.1 `Mutagen.Bethesda.Installs.GameLocations.GetGameFolders(release)`

`GameInstallationProbe.GetInstalledDirectories(GameRelease)` (`FormID Database Manager.Core/Services/GameInstallationProbe.cs:36-50`) calls `GameLocations.GetGameFolders(release)` inside an ADR-0002 catch-all and filters results with `Directory.Exists`.

Tracing Mutagen 0.53.1 (`Mutagen/Mutagen.Bethesda.Core/Installs/GameLocations.cs:18-24` -> `DI/GameLocatorLookupCache.cs:15-27` -> `GameLocator.cs:15-209`):

1. **Steam (`SteamGameSource`) — works on Linux**:
   - `GameLocator` (`Mutagen/Mutagen.Bethesda.Core/Installs/GameLocator.cs:25-38`) explicitly branches on `OperatingSystem.IsLinux()` and creates `new SteamHandler(FileSystem.Shared, null)` (passing `null` for `IRegistry`).
   - `GameFinder.StoreHandlers.Steam` `4.4.0` (`src/GameFinder.StoreHandlers.Steam/Services/SteamLocationFinder.cs`, `GetDefaultSteamInstallationPaths`) checks **8 Linux Steam installation paths in order** and picks the first directory that exists and contains `config/libraryfolders.vdf`:
     1. `$XDG_DATA_HOME/Steam` (typically `~/.local/share/Steam`)
     2. `~/.steam/debian-installation`
     3. `~/.var/app/com.valvesoftware.Steam/data/Steam` (Flatpak)
     4. `~/.var/app/com.valvesoftware.Steam/.local/share/Steam` (Flatpak)
     5. `~/snap/steam/common/.local/share/Steam` (Snap)
     6. `~/.steam/steam` (legacy / symlink)
     7. `~/.steam`
     8. `~/.local/.steam`
   - `SteamHandler.FindAllGames()` (`SteamHandler.cs`) parses `config/libraryfolders.vdf` (supporting secondary Steam libraries on other mounts / SD cards) and reads `steamapps/appmanifest_<AppId>.acf`, returning `<LibraryFolder>/steamapps/common/<InstallDir>`. Because Steam stores Proton game files in normal Linux `steamapps/common/` paths, Steam-installed Bethesda games (Skyrim, Fallout 4, Oblivion, Starfield) **do auto-locate on Linux**.
   - Missing Steam or missing library folders yield `ErrorMessage` values inside `OneOf<SteamGame, ErrorMessage>`, not exceptions; `GameLocator.TryGetSteamGameFolder` (`GameLocator.cs:129-143`) ignores errors and returns `false`.
   - Limitation: `SteamLocationFinder.FindSteam` stops at the **first** valid Steam install, so dual native + Flatpak Steam installs only scan the first one.
2. **Windows Registry (`RegistryGameSource`) — returns empty without throwing out of `GameLocator`**:
   - `GameLocator.TryGetGameDirectoryFromRegistry` (`GameLocator.cs:181-209`) calls `Registry.LocalMachine.OpenSubKey(...)` unconditionally. On Linux this throws `PlatformNotSupportedException`, which is caught by `catch (Exception)` on line 204 and converted to `false`.
   - `RegistryHelper.GetObjectFromRegistry` (`RegistryHelper.cs:9-19`) is guarded with `RuntimeInformation.IsOSPlatform(OSPlatform.Windows)` and throws `NotImplementedException` off Windows, which is never reached because `OpenSubKey` throws first.
3. **GOG (`GogGameSource`) and Xbox (`XboxGameSource`) — disabled on Linux**:
   - `GameLocator` (`GameLocator.cs:39-56`) only constructs `GOGHandler` and `XboxHandler` when `OperatingSystem.IsWindows()`, returning `default` (`null`) on Linux.
   - Consequently, `GameRelease.SkyrimSEGog` (whose only source in `GameLocator.cs:406-415` is `GogGameSource`), GOG `Oblivion`, and Xbox `Starfield` always return empty on Linux.
4. **Proton / Wine / Lutris / Heroic / Bottles — NOT wired in Mutagen**:
   - Although `GameFinder.Wine` 4.4.0 is pulled transitively by `GameFinder.StoreHandlers.Steam`, Mutagen's `GameLocator` never instantiates Wine prefix managers and never calls `SteamGame.GetProtonPrefix()`. Non-Steam Wine/Lutris/Heroic/Bottles/MO2 installations will not auto-locate and rely on Browse.
5. **Pre-existing Mutagen Enderal AppID quirk**:
   - `GameLocator.cs:381-405` configures `EnderalLE` with Steam AppID `72850` (Skyrim LE) and `EnderalSE` with Steam AppID `489830` (Skyrim SE) rather than Enderal's standalone Steam AppIDs (`933480` / `976620`). On Linux (where the Windows SureAI registry source returns `false`), selecting `EnderalSE`/`EnderalLE` returns any installed Skyrim Steam folder.
6. **Process-lifetime caching**:
   - `GameLocatorLookupCache` (`DI/GameLocatorLookupCache.cs:12-27`) caches `GetAllGameDirectories(release)` per `GameRelease` in memory for the process lifetime.
7. **Core adapter path deduplication bug**:
   - `GameInstallationProbe.GetInstalledDirectories` (`GameInstallationProbe.cs:43`) deduplicates returned directories with `.Distinct(StringComparer.OrdinalIgnoreCase)` unconditionally rather than using an OS-appropriate path comparer (unlike `PluginListSource.PathComparer` at `PluginListSource.cs:10-12`).

### 1.2 `GameInstallations.Detect(string gameDirectory)`

`GameInstallations.Detect` (`FormID Database Manager.Core/Services/GameInstallations.cs:80-170`) canonicalizes the input via `CanonicalizeDataDirectory`, derives `gameRoot = Path.GetDirectoryName(dataDirectory)`, and calls `_probe.FileExists(...)` / `_probe.DirectoryExists(...)` with hardcoded casing:
- Data files: `"Skyrim.esm"`, `"Oblivion.esm"`, `"Fallout4.esm"`, `"Starfield.esm"`, `"Enderal - Forgotten Stories.esm"` (`:88, 93, 98, 105, 144`)
- Root markers: `"Fallout4VR.exe"`, `"SkyrimSE.exe"`, `"TESV.exe"`, `"gogscripts"`, `"goggame-1746476928.info"`, `"SkyrimVR.exe"` (`:100, 142, 151, 157-158, 163`)

On Linux case-sensitive filesystems, if the Data folder is lowercase `data/` (when user selects the game root) or any marker file has different casing on disk (e.g., `skyrim.esm`, `Skyrim.ESM`, `skyrimse.exe`, `TESV.EXE`), `Detect` either returns `null` or misclassifies the release (e.g. `SkyrimSE` -> `SkyrimLE`, `Fallout4VR` -> `Fallout4`, `SkyrimSEGog` -> `SkyrimSE`).

---

## 2. Game Load Order Discovery & `Plugins.txt` on Linux

### 2.1 Critical Blocker #1: `LoadOrder.GetLoadOrderListings` Throws `InvalidOperationException` on Linux

`GameLoadOrderEnvironment.ReadGameLoadOrder` (`FormID Database Manager.Core/Services/GameLoadOrderEnvironment.cs:16-23`) calls the 3-argument overload:

```csharp
var listings = LoadOrder
    .GetLoadOrderListings(gameRelease, canonicalDataDirectory, false)
    .ToList();
```

Tracing Mutagen 0.53.1 step by step:
1. `LoadOrder.GetLoadOrderListings(GameRelease, DirectoryPath, bool, IFileSystem?)` (`Mutagen/Mutagen.Bethesda.Core/Plugins/Order/LoadOrder.cs:91-135`) builds `GetLoadOrderListingsModule`, injecting only `GameRelease`, `IFileSystem`, `DataDirectoryInjection(dataPath)`, and `TimestampedPluginListingsPreferences`.
2. `LoadOrderListingsProvider.Get()` (`Plugins/Order/DI/LoadOrderListingsProvider.cs:27-35`) combines:
   - `_implicitListingsProvider.Get()` (`ImplicitListingsProvider.cs:31-36`)
   - `_pluginListingsProvider.Get()` (`PluginListingsProvider.cs:28-48`)
   - `_cccListingsProvider.Get(throwIfMissing: false)` (`CreationClubListingsProvider.cs:46-66`)
3. For **all 10 Supported GameReleases** (`Oblivion`, `SkyrimLE`, `SkyrimSE`, `SkyrimSEGog`, `SkyrimVR`, `EnderalLE`, `EnderalSE`, `Fallout4`, `Fallout4VR`, `Starfield`):
   - `GameConstants.PluginsFileInGameFolder` is **`false`** (`Plugins/Meta/GameConstants.cs:182, 264, 391, 480`; only unsupported `OblivionRE` sets it `true` at line 189).
   - `PluginListingsProvider.Get()` routes `Oblivion` to `TimestampedPluginListingsProvider.Get()` (`:37`) and all other 9 releases to `EnabledPluginListingsProvider.Get()` (`:28`). Both read `PluginListingsPathContext.Path` (`Plugins/Order/DI/PluginListingsPathContext.cs:38-51`).
   - `PluginListingsPathContext.Path` calls `PluginListingsPathProvider.Get(release)` (`Plugins/Order/DI/PluginListingsPathProvider.cs:48-67`):
     ```csharp
     var localAppData = Environment.GetEnvironmentVariable("LocalAppData");
     if (localAppData == null)
     {
         return null;
     }
     return System.IO.Path.Combine(localAppData, GetRelativePluginsPath(release));
     ```
   - On Linux, the `LocalAppData` environment variable is **not set** by default (and env var lookup is case-sensitive on Linux, so even `LOCALAPPDATA` does not match).
   - `PluginListingsPathProvider.Get` returns `null`, and **`PluginListingsPathContext.Path` (`:43-48`) throws `InvalidOperationException`**:
     > `Could not determine plugin listings path for {release}. This typically occurs on non-Windows platforms where the LocalAppData environment variable is not set.`
4. In `FormID Database Manager.Core`, `GameLoadOrders.IsExpectedLocalAccessFailure` (`Services/GameLoadOrders.cs:198-201`) catches only `IOException | UnauthorizedAccessException | SecurityException` (ADR-0008). **`InvalidOperationException` is NOT caught**, so both `DiscoverAvailablePluginsAsync` (when selecting any game directory) and `PrepareSelectedPlugins` (during a Processing Run) **crash with an unhandled exception on Linux**.

### 2.2 What Happens When `Plugins.txt` Is Overridden or Missing (Proton / Wine Reality)

Mutagen provides an explicit path-override overload (`Mutagen/Mutagen.Bethesda.Core/Plugins/Order/LoadOrder.cs:167-180`):

```csharp
LoadOrder.GetLoadOrderListings(
    GameRelease game,
    FilePath pluginsFilePath,
    FilePath? creationClubFilePath,
    DirectoryPath dataPath,
    bool throwOnMissingMods = true,
    IFileSystem? fileSystem = null)
```

This injects `PluginListingsPathInjection(pluginsFilePath)` and `CreationClubListingsPathInjection(creationClubFilePath)`, completely bypassing `Environment.GetEnvironmentVariable("LocalAppData")`.

However, three critical behaviors apply when using or resolving `Plugins.txt` on Linux:

1. **Missing `Plugins.txt` returns zero user Plugins**:
   - Both `EnabledPluginListingsProvider.Get()` (`:28-35`) and `TimestampedPluginListingsProvider.Get()` (`:37-40`) check `_fileSystem.File.Exists(path)` and return `[]` if absent.
   - Mutagen's `LoadOrderListingsProvider` **never scans the `Data` directory** for `.esm`/`.esp`/`.esl` files. If `Plugins.txt` is absent or unlocated, only `ImplicitListings` (base game masters from `Mutagen/Mutagen.Bethesda.Core/Plugins/Implicit/Implicits.cs:24-176` — which are hidden unless Advanced Mode is on!) plus any `.ccc` entries are returned. **Zero user mods appear in the Plugin List.**
2. **Where `Plugins.txt` actually lives on Linux (Steam Proton & Wine)**:
   - Under Valve Proton, `SteamGame.GetProtonPrefix()` (`GameFinder.StoreHandlers.Steam/SteamGame.cs`, `ProtonWinePrefix.cs`) resolves the prefix to `<SteamLibrary>/steamapps/compatdata/<AppId>/pfx` with Wine user `steamuser`.
   - The game's real `Plugins.txt` therefore lives at:
     `<SteamLibrary>/steamapps/compatdata/<AppId>/pfx/drive_c/users/steamuser/AppData/Local/<GameFolder>/Plugins.txt`
     (where `<GameFolder>` matches `PluginListingsPathProvider.GetGameFolder(release)` at `PluginListingsPathProvider.cs:22-38`: `Oblivion`, `Skyrim`, `Enderal`, `Skyrim Special Edition`, `Skyrim Special Edition GOG`, `Enderal Special Edition`, `Skyrim VR`, `Fallout4`, `Fallout4VR`, `Starfield`).
   - Note filename casing: Mutagen hardcodes `"Plugins.txt"` (`PluginListingsPathProvider.cs:15`), whereas Linux Wine/Proton, MO2, Vortex, or LOOT may write `plugins.txt` (lowercase `p`).
   - For non-Steam installs (Lutris, Heroic, Bottles, standalone Wine, or MO2 profiles with per-profile `plugins.txt`), there is no single standard location for `plugins.txt`.
3. **Creation Club `.ccc` path bug in 3-arg `LoadOrder.GetLoadOrderListings`**:
   - `GetLoadOrderListingsModule` (`LoadOrder.cs:91-113`) does not override `IGameDirectoryProvider`, so StrongInject binds `GameDirectoryProvider` (`Environments/DI/EnvironmentsModule.cs:5`, `IGameDirectoryProvider.cs:11-30`), which queries `GameLocatorLookupCache` instead of `dataPath`'s parent directory!
   - `CreationClubListingsPathProvider.cs:38-41` then looks for `<AutoLocatedGameDir>/<Category>.ccc` (e.g., `Skyrim.ccc`, `Fallout4.ccc` — exact case). If the user browsed a non-Steam directory, `DirectoryProvider.Path` is `null` (or points to a different Steam install!). Passing an explicit `creationClubFilePath` via the 6-arg overload fixes this too.

### 2.3 Critical Blocker #2: Hidden `LocalAppData` Crash Inside Localized Plugin `Name` Reading

Even if `GameLoadOrderEnvironment` switches to the 6-arg `LoadOrder.GetLoadOrderListings` override (or a custom Linux load-order reader), **reading a localized Plugin (Skyrim, Fallout 4, Starfield) STILL crashes on Linux whenever `LocalAppData` is unset and any `.bsa`/`.ba2` exists in `Data/`!**

Exact call chain verified in Mutagen 0.53.1:
1. `SupportedGameReleases.cs:161-180` opens overlays via `<Game>Mod.CreateFromBinaryOverlay(path, release, parameters)`.
2. For any Plugin with `HeaderFlag.Localized` set (including `Skyrim.esm`, `Dawnguard.esm`, `Fallout4.esm`, `Starfield.esm`, and localized mods), Mutagen sets:
   `meta.StringsLookup = StringsFolderLookupOverlay.TypicalFactory(release, path.ModKey, Path.GetDirectoryName(path.Path)!, param.StringsParam, fileSystem: param.FileSystem)`
   (`Mutagen.Bethesda.Skyrim/Records/SkyrimMod_Generated.cs:23626`, `Fallout4Mod_Generated.cs:25296`, `StarfieldMod_Generated.cs:35028`; Oblivion has `UsesStrings == false` per `GameConstants.cs:173` and is unaffected).
3. During `EntryExtraction.TryExtract` (`FormID Database Manager.Core/Services/EntryExtraction.cs:62, 105`), reading `named.Name` (ADR-0005) forces `StringsFolderLookupOverlay._dictionaries.Value` (`Strings/DI/StringsFolderLookupFactory.cs:56-138`).
4. `StringsFolderLookupFactory` calls `_getApplicableArchivePaths.Get(modKey)` (`:86`).
5. `GetApplicableArchivePaths.GetInternal` (`Archives/DI/GetApplicableArchivePaths.cs:71-77`) enumerates `*.bsa` / `*.ba2` in `Data/`. If **at least one** archive file exists (true in every real Skyrim / Fallout 4 / Starfield `Data/` folder), line 76 evaluates `_archiveListingDetailsProvider.IsIni(x.Name)`.
6. `StringsFolderLookupOverlayFactoryContainer` (`Strings/StringsFolderLookupOverlay.cs:12-35`) resolves `IArchiveListingDetailsProvider` via `ArchiveModule` (`Archives/DI/ArchiveModule.cs:7`) to `CachedArchiveListingDetailsProvider` (`Archives/DI/IArchiveListingDetailsProvider.cs:14-49`).
7. `CachedArchiveListingDetailsProvider`'s lazy `_payload` (`:33-48`) calls:
   - `_getArchiveIniListings.TryGet()` -> `IniPathLookup.TryGet(release)` (`Inis/DI/IIniPathLookup.cs:22-42`): uses `Environment.GetFolderPath(SpecialFolder.MyDocuments)` (`$XDG_DOCUMENTS_DIR` or `$HOME/Documents`) + `"My Games"` (or `_gameDirectoryLookup.TryGet` for `Starfield`/`Fallout4VR`). If the `.ini` file doesn't exist, `GetArchiveIniListings.Get(path)` (`:83-86`) safely returns `[]`.
   - **`listingsProvider.Get()` (`IArchiveListingDetailsProvider.cs:37`)** -> `LoadOrderListingsProvider.Get()` -> `PluginListingsPathContext.Path` -> `Environment.GetEnvironmentVariable("LocalAppData")` -> **throws `InvalidOperationException`**!
8. `EntryExtraction.TryExtract` (`:64-73`) hands that `InvalidOperationException` to `PluginReadFailureClassifier.ClassifyRecordIssue` (`Services/PluginReadFailureClassifier.cs:136-171`). Because `InvalidOperationException` is **not** in `IsPluginDataFailureFamily` (`:256-266`, ADR-0016), the classifier throws **`UnrecognizedPluginReadFailureException`**, failing the entire Processing Run on the first localized record!

**Important constraint**: `StringsFolderLookupOverlayFactoryContainer` (`StringsFolderLookupOverlay.cs:12-35`) only accepts `GameRelease`, `IFileSystem`, `DirectoryPath`, and `StringsReadParameters` — it provides **no hook** in `BinaryReadParameters` to inject `IPluginListingsPathContext`. Setting `StringsParam.BsaFolderOverride` to an empty directory would avoid the crash only by disabling BSA-packed `.STRINGS` lookup altogether (losing display names for all base-game/BSA-localized records). By contrast, ensuring `LocalAppData` is set in the process environment (or fixing/working around it inside Mutagen's adapter boundary) prevents the crash while keeping BSA strings functional (with one caveat: if `LocalAppData` points to a directory with no `Plugins.txt`, `listingsProvider.Get()` returns implicit listings without throwing, and `CachedArchiveListingDetailsProvider.FindListedIndex` at `:115` still allows `<ModName>.bsa` / `<ModName> - *.bsa` to resolve).

---

## 3. Case-Sensitivity Pitfalls on Linux Filesystems

Linux filesystems (`ext4`, `btrfs`, `xfs`) are case-sensitive by default. Six concrete pitfalls exist across Core and Mutagen 0.53.1:

### 3.1 `GameInstallations.CanonicalizeDataDirectory()` (`Data` vs `data`)
- `GameInstallations.CanonicalizeDataDirectory` (`Services/GameInstallations.cs:56-67`) is pure path arithmetic (no I/O, ADR-0002):
  - If the last segment matches `"Data"` (`OrdinalIgnoreCase`), it preserves the input spelling (`/games/SkyrimSE/data` -> `/games/SkyrimSE/data`).
  - Otherwise, it appends literal `"Data"` (`/games/SkyrimSE` -> `/games/SkyrimSE/Data`).
- **Pitfalls on Linux**:
  1. If a game root contains lowercase `data/` (common in manual extracts, Steam/Proton installs, or mod packs), selecting the game root produces `/games/SkyrimSE/Data` (non-existent on Linux), breaking both `GameInstallations.Detect` and Plugin discovery.
  2. Selecting `/games/SkyrimSE` produces `DataDirectory = "/games/SkyrimSE/Data"`, while selecting `/games/SkyrimSE/data` produces `"/games/SkyrimSE/data"`. Because `PluginListSource` uses `StringComparer.Ordinal` on non-Windows (`Services/PluginListSource.cs:10-12`), those two sources compare **unequal**, breaking the ADR-0002/ADR-0011 invariant that a game root and its Data directory resolve to one `PluginListSource`.

### 3.2 `ModKey.ToString()` Lowercases All Plugin Extensions
- `ModKey.TryConvertExtensionToType` (`Mutagen/Mutagen.Bethesda.Kernel/Plugins/ModKey.cs:370-390`) parses `.esm`/`.esp`/`.esl` case-insensitively into `ModType`.
- `ModKey.ToString()` (`ModKey.cs:133-142`) reconstructs the filename using `ModType.GetFileExtension()` (`ModType.cs:23-32` -> `Constants.cs:5-7`: lowercase `"esm"`, `"esp"`, `"esl"`).
- `GameLoadOrderEnvironment.TranslateGameLoadOrder` (`Services/GameLoadOrderEnvironment.cs:80`) extracts `listing.ModKey.FileName.ToString()`, which **always lowercases the extension**.
- `GameLoadOrderEnvironment.ObservePluginFile` (`:30-34`) then checks `File.Exists(Path.Combine(canonicalDataDirectory, listing.PluginName))`.
- **Consequence on Linux**:
  - Any Plugin file on disk with an uppercase or mixed-case extension (`MyMod.ESP`, `Skyrim.ESM`, `Patch.ESL`) is **never found** (`IsAvailable = false`), even when `Plugins.txt` spelled it with the exact same uppercase extension!
  - Any Plugin whose filename casing on disk differs from `Plugins.txt` (e.g., `Hearthfires.esm` vs `HearthFires.esm`, `mymod.esp` vs `MyMod.esp`) is also marked `IsAvailable = false` and either hidden from discovery or reported as a Skipped Plugin.

### 3.3 Mutagen Internal Load-Order File Checks Are Exact-Case
- `ImplicitListingsProvider.Get()` (`Plugins/Order/DI/ImplicitListingsProvider.cs:34`): `_fileSystem.File.Exists(Path.Combine(DataFolder.Path, x.FileName.String))` — misses `skyrim.esm`, `Hearthfires.esm`, `Skyrim.ESM`, etc.
- `CreationClubListingsProvider.Get()` (`Plugins/Order/DI/CreationClubListingsProvider.cs:63`): `_fileSystem.File.Exists(Path.Combine(DirectoryProvider.Path, x.ModKey.FileName))` — exact-case check on both `<Category>.ccc` and each CC plugin file.
- `TimestampAligner.AlignToTimestamps` (`Plugins/Order/DI/TimestampAligner.cs:91-92`, Oblivion): `_FileSystem.File.Exists(Path.Combine(dataPath.Path, key.ModKey.FileName))` — silently drops any Oblivion plugin whose disk casing differs from `ModKey.FileName` (since `throwOnMissingMods: false`).

### 3.4 Master Resolution (`SeparatedMasterPackage` / Starfield)
- **In-memory lookup is safe**: `ModKey.Equals` and `ModKey.GetHashCode` (`ModKey.cs:76, 101-106`) compare `Name` with `StringComparison.OrdinalIgnoreCase` and `Type` by enum. Once `MasterFlagsLookup` (`LoadOrder<IModMasterStyledGetter>`) is populated, `SeparatedMasterPackage.Separate` (`Plugins/Masters/SeparatedMasterPackage.cs:203`) resolves `MAST` master references case-insensitively.
- **Disk-availability cascade**: `GameLoadOrderEnvironment.PreparePluginReads` (`Services/GameLoadOrderEnvironment.cs:49-56`) only calls `KeyedMasterStyle.FromPath(...)` for listings where `pluginFile.IsAvailable == true`. If a Starfield master file on disk (`starfield.esm` or `MyMaster.ESM`) failed exact-case `ObservePluginFile`, it is omitted from `MasterFlagsLookup`, causing `SeparatedMasterPackage.Separate` to throw `MissingModException` -> **`UnresolvableMasterException` fails the entire Processing Run** (ADR-0006).

### 3.5 Loose `.STRINGS` and `.bsa`/`.ba2` Discovery Inside Mutagen
- `StringsFolderLookupFactory.cs:51`: hardcodes `Path.Combine(_dataDirectoryProvider.Path, "Strings")` (capital `S`); misses lowercase `strings/` on Linux.
- `StringsFolderLookupFactory.cs:63` + `StringsUtility.cs:10` (`StringsFileExtension = "STRINGS"`): calls `stringsFolderPath.Value.EnumerateFiles(searchPattern: $"{modKey.Name}*STRINGS", ...)`. `Noggog.CSharpExt` `IFileSystemExt.EnumerateFilePaths` (`Noggog.CSharpExt/Extensions/IFileSystemExt.cs:528`) calls `IDirectory.EnumerateFiles(path, searchPattern)` without `EnumerationOptions { MatchCasing = CaseInsensitive }`, which on Linux defaults to **case-sensitive** matching. Any loose `.strings`/`.dlstrings`/`.ilstrings` file with lowercase extension or mismatched mod-name casing is silently skipped!
- `GetApplicableArchivePaths.cs:72` + `ArchiveExtensionProvider.cs:29, 32`: calls `EnumerateFilePaths(dataDir, searchPattern: "*.bsa" / "*.ba2")` — case-sensitive on Linux, so `.BSA`/`.BA2` archives are missed. (Once an archive is opened, internal folder/file matching via `TryGetFolder("strings", ...)` and `StringsUtility.TryRetrieveInfoFromString` is case-insensitive.)

### 3.6 `FormIdRecordStore` & `FormIdTextIngestion`
- **No case-sensitivity bugs in data semantics**: `FormIdRecordStore.cs` uses explicit `COLLATE NOCASE` in SQL (`:263, 299, 555, 558, 675, 683, 740`) and `StringComparer.OrdinalIgnoreCase` in C# (`:295, 799`). `FormIdTextIngestion.cs:37` uses `StringComparer.OrdinalIgnoreCase`. Both preserve source casing while matching Plugins case-insensitively (per Glossary).
- Database file paths on disk follow standard Linux case sensitivity (expected).

---

## 4. `.NET 10` `LocalApplicationData` & Other Platform Assumptions in Core, Dependencies, and Tests

### 4.1 `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)` on Linux `.NET 10`

From `dotnet/runtime` `release/10.0` `Environment.GetFolderPathCore.Unix.cs`:
- `GetSpecialFolder(SpecialFolder.LocalApplicationData)` returns:
  1. `$XDG_DATA_HOME` if set and starting with `'/'`;
  2. Otherwise `Path.Combine(home, ".local", "share")` (typically `/home/<user>/.local/share`; falls back to `"/.local/share"` if `$HOME` cannot be determined).
- Combined with `ProcessingRunAdmission.CreateDefaultDatabasePath` (`Services/ProcessingRunAdmission.cs:12-13, 132-138`), the default database path on Linux is:
  `$XDG_DATA_HOME/FormID Database Manager/Databases/<TableName>.db` (or `~/.local/share/FormID Database Manager/Databases/<TableName>.db`).
- **Important `.NET 10` pitfall (`SpecialFolderOption.None`)**:
  - `UserWorkflow.Create` (`Services/UserWorkflow.cs:165`) calls the 1-arg `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)`, which defaults to `SpecialFolderOption.None`.
  - In `Environment.GetFolderPathCore.Unix.cs`, `SpecialFolderOption.None` verifies readability via `Interop.Sys.Access(path, R_OK)` and **returns `string.Empty`** if the directory does not yet exist on disk!
  - On minimal Linux accounts, CI containers, or freshly configured custom `$XDG_DATA_HOME` paths where the directory hasn't been created yet, `defaultDatabaseRoot` becomes `""`, causing `ProcessingRunAdmission.Admit` (`:97-100`) to refuse every real run without a manual DB path with `RunRejectionReason.NoDatabaseLocation`.
  - Using `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)` resolves the path without creating any directory (preserving ADR-0001's rule that composition creates nothing and `FormIdRecordStore.OpenAsync` creates missing parent directories).

### 4.2 SQLite Native Binaries & Encodings on `linux-x64`
- **SQLite**: `Microsoft.Data.Sqlite` `10.0.10` pulls `SQLitePCLRaw.bundle_e_sqlite3` `2.1.11` -> `SQLitePCLRaw.lib.e_sqlite3` `2.1.11`, which bundles `runtimes/linux-x64/native/libe_sqlite3.so` (glibc) and `runtimes/linux-musl-x64/native/libe_sqlite3.so` (musl). No additional NuGet package is needed for Linux x64.
- **SQLite PRAGMAs**: `FormIdRecordStore.ConfigureConnectionAsync` (`FormIdRecordStore.cs:518-524`) enables `journal_mode = WAL`, `synchronous = NORMAL`, `cache_size = -64000`, `mmap_size = 268435456`, `temp_store = MEMORY` (and `temp_store = FILE` for text staging at `:671`). All are supported on local Linux x64 filesystems. (Standard SQLite caveat: WAL mode on network mounts like NFS/CIFS can fail if locking is unsupported.)
- **Mutagen Windows-1252 / CodePages**: `MutagenEncoding` (`Mutagen/Mutagen.Bethesda.Core/Strings/DI/MutagenEncodingProvider.cs:32-45`) accesses `CodePagesEncodingProvider.Instance.GetEncoding(1252)` directly without relying on global `Encoding.RegisterProvider`, so legacy Bethesda string encodings work cleanly on Linux.
- **`Noggog.CSharpExt` `FilePath` / `DirectoryPath`**: `FilePath.cs:53, 72` and `DirectoryPath.cs:209, 239` convert `'\\'` to `'/'` on Linux via `CleanDirectorySeparators` (`IFileSystemExt.cs:603-612`) and always compare paths with `StringComparison.OrdinalIgnoreCase`.

### 4.3 `FormID Database Manager.Core` Platform Audit
- `FormID Database Manager.Core.csproj` targets `net10.0` with zero Windows TFMs and zero UI framework references.
- `PluginListSource.cs:10-12` already switches path equality by OS (`OperatingSystem.IsWindows() ? OrdinalIgnoreCase : Ordinal`).
- `ProcessingRunPresentation.cs:401, 571` uses `Environment.NewLine` (OS-appropriate).
- **Remaining Core items to address**:
  1. `GameLoadOrderEnvironment.cs:19-21`: 3-arg `LoadOrder.GetLoadOrderListings` crashes on Linux (`LocalAppData` unset); also lacks Proton/Linux `Plugins.txt` resolution and case-insensitive file matching in `ObservePluginFile` (`:30-34`).
  2. `MutagenPluginReader.cs` / localized Plugin `.Name` reading: triggers Mutagen's internal `CachedArchiveListingDetailsProvider` -> `LocalAppData` crash when any `.bsa`/`.ba2` is in `Data/`.
  3. `GameInstallations.cs`: `CanonicalizeDataDirectory` (`:64-66`) always appends `"Data"` (breaking lowercase `data/` roots) and `Detect` (`:88-168`) uses exact-case `FileExists`/`DirectoryExists`.
  4. `GameInstallationProbe.cs:43`: `.Distinct(StringComparer.OrdinalIgnoreCase)` on Linux directory paths.
  5. `UserWorkflow.cs:165`: `Environment.GetFolderPath(LocalApplicationData)` uses `SpecialFolderOption.None` instead of `DoNotVerify`.

### 4.4 `FormID Database Manager.Tests` Linux Audit
Tests that **will fail** on Linux x64 today or hide Linux bugs:
1. **`GameInstallationsTests.cs:46, 59`**: `[InlineData("\\")]` trailing-separator theory cases fail on Linux because `\` is a valid filename character, not a directory separator, on Unix. (`PluginListSourceTests.cs:54-58` already guards this; `GameInstallationsTests.cs` does not.)
2. **`GameContextTests.cs:495`**: `Assert.Equal(@"D:\Games\Skyrim\Data", Assert.Single(Refreshes).DataDirectory);` fails on Linux because `CanonicalizeDataDirectory(@"D:\Games\Skyrim")` resolves against the current working directory with `/` separators (`<cwd>/D:\Games\Skyrim/Data`).
3. **`CoreProjectBoundaryTests.cs:192, 592, 714` & `WinUiPlatformServiceSourceTests.cs`**: explicitly inspect `FormID Database Manager.WinUI` source files (expected to be migrated when replacing WinUI with Avalonia).
4. **`InMemoryGameInstallationProbe.cs:28-29` masks Linux bugs**: uses `StringComparer.OrdinalIgnoreCase` unconditionally, so `GameInstallationsDetectionTests.cs:352` (`Detect_DataDirectoryInAnyCasing_MatchesThePlainForm`) passes on Linux despite real-filesystem case sensitivity.
5. **No Linux load-order coverage**: no test invokes `GameLoadOrderEnvironment.ReadGameLoadOrder` (the real Mutagen `LoadOrder.GetLoadOrderListings` path), leaving Critical Blocker #1 untested.
6. **`GameInstallationProbeTests.cs:81-91`**: `directoryInfo.Attributes |= FileAttributes.ReadOnly` relies on Windows attribute behavior; verify non-root vs root behavior on Linux CI (on Linux, root bypasses read-only `chmod` bits, and removing write bits behaves differently from Windows' directory read-only flag).
7. **`UserWorkflowTests.cs:1088-1096`**: asserts equality with `Environment.GetFolderPath(LocalApplicationData)` (1-arg); must stay aligned if `UserWorkflow.Create` adopts `SpecialFolderOption.DoNotVerify`.
8. **Windows path literals in unit tests**: ~17 test files use `@"C:\Games\..."` / `"C:\\Games\\Sky\0rim"` literals. Most pass incidentally on Linux (treated as relative filenames, and `\0` still throws `ArgumentException` in `Path.GetFullPath`), but switching to `Path.Combine(Path.GetTempPath(), ...)` or OS-neutral helpers avoids brittle assumptions like `GameContextTests.cs:495`.

---

## 5. Implications & Open Decisions for Map #154

These findings directly affect upcoming design decisions and ADRs (notably **ADR-0002**, **ADR-0008**, and **ADR-0015/0016**):

1. **Linux `Plugins.txt` / Load Order Strategy (ADR-0008)**:
   - On Linux, `GameLoadOrderEnvironment.ReadGameLoadOrder` cannot call 3-arg `LoadOrder.GetLoadOrderListings(release, dataPath, false)` without crashing.
   - Decision needed: How should Linux discover the Game Load Order? Options include:
     - **(a)** Auto-locate Steam Proton prefix `Plugins.txt` (via `GameFinder.StoreHandlers.Steam`'s `GetProtonPrefix()` matching the canonical Data directory, searching `Plugins.txt`/`plugins.txt` case-insensitively) + pass via Mutagen's 6-arg `LoadOrder.GetLoadOrderListings(release, pluginsFilePath, cccFilePath, dataPath, false)` — AND decide what happens when no `Plugins.txt` exists (e.g., non-Steam Wine/Lutris/MO2 or unlaunched game): fall back to scanning `Data/` for `.esm`/`.esp`/`.esl` (alphabetical/masters-first), or allow an optional `Plugins.txt` picker, or show a clear message?
     - **(b)** Note that Mutagen's `CachedArchiveListingDetailsProvider` (Blocker #2) **also** reads `Environment.GetEnvironmentVariable("LocalAppData")` inside localized Plugin `Name` extraction. Any Linux solution must account for this (e.g., inspecting whether setting `LocalAppData` or using a custom `IFileSystem` / upstream Mutagen fix is cleanest without violating ADR-0015/0017 boundaries).
2. **Linux Case-Sensitivity Policy (ADR-0002 & ADR-0008)**:
   - Should `GameInstallations.CanonicalizeDataDirectory()` remain pure (no I/O, per ADR-0002), or should disk-probing callers (`GameInstallations.Detect`, `GameLoadOrderEnvironment.ObservePluginFile`, `GameLoadOrders`) resolve actual on-disk casing (`data` vs `Data`, `MyMod.ESP` vs `MyMod.esp`) on case-sensitive filesystems?
   - Note that resolving actual on-disk Plugin filenames in `GameLoadOrderEnvironment.ObservePluginFile` (by enumerating `canonicalDataDirectory` once with case-insensitive matching, instead of exact-case `File.Exists(Path.Combine(...))`) fixes both `ModKey.ToString()` extension lowercasing AND mixed-case `Plugins.txt`/disk mismatches AND Starfield `MasterFlagsLookup` failures — all behind the existing `IGameLoadOrderEnvironment` seam!
3. **`UserWorkflow.Create` `SpecialFolderOption.DoNotVerify`**:
   - Low-risk, high-value fix for Linux containers/fresh profiles without violating ADR-0001.
4. **Linux CI Test Gate**:
   - Adding a `ubuntu-latest` `dotnet test` job (for `Core` + `Tests`) will immediately verify Linux path handling, Mutagen behavior, and SQLite native loading once the Avalonia shell and Core Linux fixes land.
