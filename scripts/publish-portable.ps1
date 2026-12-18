param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputPath = "publish/FormID-Database-Manager-portable-win-x64.zip"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = "publish/FormID-Database-Manager-portable-win-x64.zip"
}

$projectPath = Join-Path $repoRoot "FormID Database Manager.Avalonia/FormID Database Manager.Avalonia.csproj"

# Resolve the TargetFramework from the project so the output path tracks the csproj
# instead of hardcoding a TFM/RID string that silently breaks when the csproj changes.
$targetFramework = (dotnet msbuild $projectPath -getProperty:TargetFramework 2>$null | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($targetFramework)) {
    throw "Could not resolve TargetFramework from $projectPath (exit code: $LASTEXITCODE)."
}

$portableDir = Join-Path $repoRoot "FormID Database Manager.Avalonia/bin/$Configuration/$targetFramework/win-x64/publish"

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
