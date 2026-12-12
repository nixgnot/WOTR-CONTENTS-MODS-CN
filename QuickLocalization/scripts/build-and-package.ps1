param(
    [string]$Configuration = "Release",
    [string]$WrathInstallDir = "D:\SteamLibrary\steamapps\common\Pathfinder Second Adventure",
    [switch]$Deploy,
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

$QlDir = Split-Path -Parent $PSScriptRoot
$ProjPath = Join-Path $QlDir "QuickLocalization.csproj"
$TestsPath = Join-Path $QlDir "QuickLocalization.Tests\QuickLocalization.Tests.csproj"
$InfoPath = Join-Path $QlDir "Info.json"

if (-not $SkipTests) {
    Write-Host "== Running unit tests =="
    dotnet test $TestsPath -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed ($LASTEXITCODE)" }
}

Write-Host "== Building QuickLocalization ($Configuration) =="
dotnet build $ProjPath -c $Configuration -p:WrathInstallDir="$WrathInstallDir"
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$Info = Get-Content $InfoPath -Raw -Encoding UTF8 | ConvertFrom-Json
$Version = $Info.Version
if ([string]::IsNullOrWhiteSpace($Version)) { throw "Info.json missing Version" }

$OutDir = Join-Path $QlDir "bin\$Configuration"
$DistDir = Join-Path $QlDir "dist"
$ZipPath = Join-Path $DistDir "QuickLocalization-$Version.zip"
New-Item -ItemType Directory -Force -Path $DistDir | Out-Null

# 仅打包运行时必需文件，绝对不包含 Localization/、TTTLocalization/、Settings.xml、Feedback/ 或源码
$PayloadFiles = @(
    @{ Src = (Join-Path $OutDir "QuickLocalization.dll"); Name = "QuickLocalization.dll" },
    @{ Src = (Join-Path $QlDir "Info.json"); Name = "Info.json" },
    @{ Src = (Join-Path $QlDir "config.json"); Name = "config.json" }
)

foreach ($item in $PayloadFiles) {
    if (-not (Test-Path $item.Src)) { throw "Missing artifact: $($item.Src)" }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$TempZip = Join-Path $DistDir ([IO.Path]::GetRandomFileName())
try {
    $archive = [IO.Compression.ZipFile]::Open($TempZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($item in $PayloadFiles) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $item.Src, "QuickLocalization/$($item.Name)")
        }
    } finally {
        $archive.Dispose()
    }
    Move-Item -LiteralPath $TempZip -Destination $ZipPath -Force
} finally {
    if (Test-Path -LiteralPath $TempZip) { Remove-Item -LiteralPath $TempZip }
}

$ZipHash = (Get-FileHash $ZipPath -Algorithm SHA256).Hash
$DllHash = (Get-FileHash (Join-Path $OutDir "QuickLocalization.dll") -Algorithm SHA256).Hash
Write-Host "Packaged: $ZipPath ($((Get-Item $ZipPath).Length) bytes)"
Write-Host "ZIP SHA256: $ZipHash"
Write-Host "DLL SHA256: $DllHash"

if ($Deploy) {
    $TargetDir = Join-Path $WrathInstallDir "Mods\QuickLocalization"
    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null

    # 备份旧版文件与残留源码到 backup_legacy，严禁动用户的 Localization/、TTTLocalization/、Settings.xml、sync_state.json、Feedback/
    $BackupDir = Join-Path $TargetDir "backup_legacy"
    $LegacySourcePatterns = @("*.cs", "*.csproj", "*.sln", ".gitignore", "QuickLocalization.dll", "QuickLocalization.dll.*.cache", "Info.json", "config.json")
    $HasBackedUp = $false
    foreach ($pat in $LegacySourcePatterns) {
        Get-ChildItem $TargetDir -Filter $pat -File -ErrorAction SilentlyContinue | ForEach-Object {
            if (-not $HasBackedUp) {
                New-Item -ItemType Directory -Force -Path $BackupDir | Out-Null
                $HasBackedUp = $true
            }
            Move-Item $_.FullName (Join-Path $BackupDir $_.Name) -Force
        }
    }

    foreach ($item in $PayloadFiles) {
        Copy-Item $item.Src (Join-Path $TargetDir $item.Name) -Force
    }
    Write-Host "Safely deployed QuickLocalization v$Version -> $TargetDir (user Localization/TTTLocalization/Settings preserved)"
}
