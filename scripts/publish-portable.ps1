param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputPath = "",
    # Temporary switch during side-by-side WinUI/Avalonia migration; removed at cutover (#167).
    [ValidateSet("WinUI", "Avalonia")]
    [string]$Shell = "WinUI"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = if ($Shell -eq "Avalonia") {
        "publish/FormID-Database-Manager-avalonia-portable-win-x64.zip"
    }
    else {
        "publish/FormID-Database-Manager-portable-win-x64.zip"
    }
}

$projectPath = if ($Shell -eq "Avalonia") {
    Join-Path $repoRoot "FormID Database Manager.Avalonia/FormID Database Manager.Avalonia.csproj"
}
else {
    Join-Path $repoRoot "FormID Database Manager.WinUI/FormID Database Manager.WinUI.csproj"
}

# Resolve the TargetFramework from the project so the output path tracks the csproj
# instead of hardcoding a TFM/RID string that silently breaks when the csproj changes.
$targetFramework = (dotnet msbuild $projectPath -getProperty:TargetFramework 2>$null | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($targetFramework)) {
    throw "Could not resolve TargetFramework from $projectPath (exit code: $LASTEXITCODE)."
}

$portableDir = if ($Shell -eq "Avalonia") {
    Join-Path $repoRoot "FormID Database Manager.Avalonia/bin/$Configuration/$targetFramework/win-x64/publish"
}
else {
    Join-Path $repoRoot "FormID Database Manager.WinUI/bin/x64/$Configuration/$targetFramework/win-x64"
}

if ([System.IO.Path]::IsPathRooted($OutputPath)) {
    $zipPath = $OutputPath
}
else {
    $zipPath = Join-Path $repoRoot $OutputPath
}

$zipDirectory = Split-Path -Parent $zipPath
if (!(Test-Path $zipDirectory)) {
    New-Item -ItemType Directory -Path $zipDirectory -Force | Out-Null
}

if (Test-Path $portableDir) {
    Remove-Item -Path $portableDir -Recurse -Force
}

if ($Shell -eq "Avalonia") {
    Write-Host "Publishing portable self-contained Avalonia app..."
    $publishArgs = @(
        "publish"
        $projectPath
        "-c"
        $Configuration
        "-r"
        "win-x64"
        "--self-contained"
        "true"
        "-o"
        $portableDir
        "-p:PublishSingleFile=false"
        "-p:PublishTrimmed=false"
        "-p:PublishReadyToRun=false"
    )

    if ($Configuration -eq "Release") {
        $publishArgs += @(
            "-p:DebugType=none"
            "-p:DebugSymbols=false"
            "-p:CopyOutputSymbolsToPublishDirectory=false"
        )
    }

    dotnet @publishArgs

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for the portable Avalonia app."
    }

    if (!(Test-Path $portableDir)) {
        throw "Expected portable directory was not created: $portableDir"
    }

    if ($Configuration -eq "Release") {
        # Native NuGet packages (SkiaSharp, HarfBuzzSharp) ship prebuilt PDBs that
        # MSBuild symbol properties do not suppress; strip them before packaging Release builds.
        Get-ChildItem -Path $portableDir -Recurse -File -Filter "*.pdb" | Remove-Item -Force
    }

    $requiredFiles = @(
        "FormID Database Manager.exe"
        "FormID Database Manager.dll"
        "FormID Database Manager.deps.json"
        "FormID Database Manager.runtimeconfig.json"
        "FormID Database Manager.Core.dll"
        "coreclr.dll"
        "hostfxr.dll"
        "hostpolicy.dll"
        "libSkiaSharp.dll"
        "libHarfBuzzSharp.dll"
        "av_libglesv2.dll"
        "e_sqlite3.dll"
    )

    foreach ($requiredFile in $requiredFiles) {
        $requiredPath = Join-Path $portableDir $requiredFile
        if (!(Test-Path -Path $requiredPath -PathType Leaf)) {
            throw "Expected portable file was not created: $requiredPath"
        }
    }

    $forbiddenPatterns = @(
        "*.msix"
        "*.appx"
        "*.appxrecipe"
        "*.xbf"
        "*.pri"
        "Microsoft.WindowsAppRuntime.dll"
        "*.so"
        "*.dylib"
    )

    if ($Configuration -eq "Release") {
        $forbiddenPatterns += "*.pdb"
    }

    $forbiddenArtifacts = @(Get-ChildItem -Path $portableDir -Recurse -File -Include $forbiddenPatterns)
    if ($forbiddenArtifacts.Count -gt 0) {
        $foundList = ($forbiddenArtifacts | ForEach-Object { $_.FullName }) -join ", "
        throw "Forbidden artifacts are not allowed in the portable output: $foundList"
    }
}
else {
    Write-Host "Building portable self-contained WinUI app..."
    $buildArgs = @(
        "build"
        $projectPath
        "-c"
        $Configuration
        "-p:Platform=x64"
        "-r"
        "win-x64"
        "--self-contained"
    )

    dotnet @buildArgs

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed for the portable WinUI app."
    }

    if (!(Test-Path $portableDir)) {
        throw "Expected portable directory was not created: $portableDir"
    }

    $requiredFiles = @(
        "FormID Database Manager.WinUI.exe"
        "FormID Database Manager.WinUI.pri"
        "App.xbf"
        "MainWindow.xbf"
        "coreclr.dll"
        "hostfxr.dll"
        "Microsoft.WindowsAppRuntime.dll"
    )

    foreach ($requiredFile in $requiredFiles) {
        $requiredPath = Join-Path $portableDir $requiredFile
        if (!(Test-Path -Path $requiredPath -PathType Leaf)) {
            throw "Expected portable file was not created: $requiredPath"
        }
    }

    $msixArtifacts = @(Get-ChildItem -Path $portableDir -Recurse -File -Include "*.msix", "*.appx", "*.appxrecipe")
    if ($msixArtifacts.Count -gt 0) {
        throw "MSIX artifacts are not allowed in the portable output: $($msixArtifacts[0].FullName)"
    }
}

if (Test-Path $zipPath) {
    Remove-Item -Path $zipPath -Force
}

Write-Host "Creating portable zip..."
Compress-Archive -Path (Join-Path $portableDir "*") -DestinationPath $zipPath -Force

Write-Host ""
Write-Host "Portable output:"
Write-Host "  - $portableDir"
Write-Host "Portable zip:"
Write-Host "  - $zipPath"
