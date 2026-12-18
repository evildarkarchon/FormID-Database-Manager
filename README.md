# FormID Database Manager

FormID Database Manager is an Avalonia desktop application that provides a robust and user-friendly interface for
creating SQLite databases that store the FormIDs and their associated EditorID or Name value (if any) from Bethesda
game plugins.

## Supported Games

- The Elder Scrolls IV: Oblivion
- The Elder Scrolls V: Skyrim (LE, SE, SE GOG, VR)
- Enderal (LE, SE)
- Fallout 4 (including VR)
- Starfield

## Supported Platforms

- **Windows x64**: primary native build, test, CI, and portable runtime target.
- **Linux**: supported via **Wine/Proton** running the Windows x64 portable build (native Linux builds are not
  supported).

## Features

- Automatic game detection from directory structure
- Plugin list loading with filtering and selection
- Batch processing of plugins into a SQLite database
- Import from pipe-delimited FormID text files (`plugin|formid|entry`)
- Update mode to replace existing plugin entries
- Dry-run mode to preview processing without opening or writing the database
- Progress reporting with cancellation support

---

## Technical Overview

### Framework and Technologies

- **C#** / **.NET 10.0**
- **Avalonia `12.2.2`** (`Avalonia.Themes.Fluent2`): Desktop UI framework
- **CommunityToolkit.Mvvm**: MVVM source generators and observable state
- **Mutagen**: Bethesda plugin parsing library
- **Microsoft.Data.Sqlite**: SQLite database access
- **xUnit** + **Avalonia.Headless.XUnit** + **Moq**: Testing framework

---

## Getting Started

### Prerequisites

- [.NET SDK 10.0](https://dotnet.microsoft.com/download) or later
- Windows 10/11 (x64) for native solution builds, tests, and runs (on Linux, run the Windows x64 portable build via
  Wine/Proton)

### Build

The supported build host is Windows x64; non-Windows solution builds are intentionally unsupported.

```powershell
dotnet build "FormID Database Manager.slnx"
```

### Run

```powershell
dotnet run --project "FormID Database Manager.Avalonia"
```

### Test

Run the non-performance Core test suite and the Avalonia headless UI test suite:

```powershell
dotnet test "FormID Database Manager.Tests" --filter "Category!=ManualPerformance&Category!=PerformanceRegression&Category!=LoadTest&Category!=StressTest"
dotnet test "FormID Database Manager.Avalonia.Tests"
```

### Coverage (Machine + Human Readable)

```powershell
pwsh ./scripts/run-coverage.ps1
```

This generates:
- Cobertura XML: `coverage/coverage.cobertura.xml`
- JSON: `coverage/coverage.json`
- HTML report: `coverage/report/index.html`

Optional (open the HTML report automatically):

```powershell
pwsh ./scripts/run-coverage.ps1 -OpenReport
```

### Publish

Portable self-contained, Windows x64 (primary):

```powershell
pwsh ./scripts/publish-portable.ps1
```

This publishes a self-contained Windows x64 build and packages it into
`publish/FormID-Database-Manager-portable-win-x64.zip`.

Runtime and distribution notes:

- Portable output carries the .NET and Avalonia native runtimes with the app; no installer or separate runtime
  installation is required.
- Unzip `publish/FormID-Database-Manager-portable-win-x64.zip` and run `FormID Database Manager.exe` from the extracted
  folder.
- Supported natively on Windows x64, and on Linux via Wine/Proton running the Windows x64 portable build (native Linux
  builds are not supported).
- The app is unsigned, so Windows SmartScreen warnings are expected until code signing is configured.
- When no database path is selected, generated databases are written under
  `%LOCALAPPDATA%\FormID Database Manager\Databases`.

---

## Project Structure

- **`FormID Database Manager.Core/`**: UI-neutral application core
  - `Models/` — Data models
  - `ViewModels/` — MVVM view models
  - `Services/` — Business logic, dispatcher/file-dialog abstractions, database, plugin processing, and game detection
- **`FormID Database Manager.Avalonia/`**: Avalonia `12.2.2` desktop application shell
  - `Program.cs` — Desktop entry point
  - `App.axaml` / `App.axaml.cs` — Application startup, Fluent2 theme, and styles
  - `MainWindow.axaml` / `MainWindow.axaml.cs` — Main UI window and workflow event handlers
  - `Controls/` — Custom controls (`MessageBanner`)
  - `Services/` — Avalonia dispatcher and storage-provider picker implementations
- **`FormID Database Manager.Avalonia.Tests/`**: Headless UI, platform-service, and shell architecture tests
- **`FormID Database Manager.Tests/`**: Unit, integration, architecture, and performance tests
- **`FormID Database Manager.TestUtilities/`**: Shared test fixtures, fakes, mocks, and builders

---

## Contributing

Contributions are welcome! Please follow the steps below to contribute:

1. Fork the repository.
2. Create your branch (`git checkout -b feature/new-feature`).
3. Commit your changes (`git commit -m "Add new feature"`).
4. Push to the branch (`git push origin feature/new-feature`).
5. Open a pull request.

---

## License

This project is licensed under the [GPL-3.0 License](https://www.gnu.org/licenses/gpl-3.0.en.html). Feel free to use,
modify, and distribute the code as needed.

---

## Acknowledgements

- [Avalonia](https://avaloniaui.net/) (`12.2.2`) for the desktop application framework.
- [Mutagen](https://github.com/Mutagen-Modding/Mutagen) for Bethesda plugin parsing.

---

## Contact

For inquiries or support, please contact me at `evildarkarchon@gmail.com`.
