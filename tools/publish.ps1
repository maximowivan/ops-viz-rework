param(
    [string]$Version = "3.6.0",
    [switch]$SkipX86
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\OpsVizRework.App\OpsVizRework.App.csproj"
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Path $dist -Force | Out-Null

function Invoke-Publish([string]$name, [string]$rid, [string[]]$extra) {
    $outDir = Join-Path $dist $name
    Write-Host "==> publish $name ($rid)"
    & dotnet publish $project -c Release -r $rid --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:Version=$Version -o $outDir @extra
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $name (exit $LASTEXITCODE)" }
}

# 1. Single-file win-x64.
Invoke-Publish "OpsVizRework-win64" "win-x64" @(
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true"
)

# 2. Folder build win-x64 (fallback if antivirus dislikes single-file).
Invoke-Publish "OpsVizRework-win64-folder" "win-x64" @(
    "-p:PublishSingleFile=false"
)

# 3. x86 (for 32-bit PI SDK COM only).
if (-not $SkipX86) {
    Invoke-Publish "OpsVizRework-win32" "win-x86" @(
        "-p:PublishSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true"
    )
}

# Archives.
$zip64 = Join-Path $dist "OpsVizRework-v$Version-win64.zip"
$zipFolder = Join-Path $dist "OpsVizRework-v$Version-win64-folder.zip"
Compress-Archive -Path (Join-Path $dist "OpsVizRework-win64\*") -DestinationPath $zip64 -Force
Compress-Archive -Path (Join-Path $dist "OpsVizRework-win64-folder\*") -DestinationPath $zipFolder -Force
$archives = @($zip64, $zipFolder)
if (-not $SkipX86) {
    $zip86 = Join-Path $dist "OpsVizRework-v$Version-x86-win32.zip"
    Compress-Archive -Path (Join-Path $dist "OpsVizRework-win32\*") -DestinationPath $zip86 -Force
    $archives += $zip86
}

Write-Host ""
Write-Host "Готово. Артефакты:"
Get-ChildItem (Join-Path $dist "OpsVizRework-win64\OpsVizRework.exe") |
    ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName, ($_.Length / 1MB) }
Get-ChildItem $archives | ForEach-Object { "{0}  {1:N1} MB" -f $_.FullName, ($_.Length / 1MB) }
