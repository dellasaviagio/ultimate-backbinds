<#
.SYNOPSIS
  Builds a ready-to-share Ultimate BackBinds release.

.DESCRIPTION
  Produces, under dist\:
    - win-x64\UltimateBackBinds.exe and UltimateBackBinds-win-x64.zip: the portable build, one
      self-contained file (the .NET runtime is embedded, so the target PC needs nothing installed);
      every build also carries LICENSE and THIRD-PARTY-NOTICES.md;
    - win-x64-installer-files\: the folder build used by the installer (exe plus the native WPF
      libraries side by side, so nothing is extracted to the user's temp folder);
    - UltimateBackBinds-Setup-<version>.exe: the installer (Program Files), when Inno Setup 6 is
      installed (winget install JRSoftware.InnoSetup); otherwise this step is skipped with a note;
    - SHA256SUMS.txt: sha256sum-style lines (LF) for the installer and the zip, uploaded with them to
      the GitHub release; the app's one-click update refuses an installer without a matching line.

  Requires the .NET 10 SDK on the build machine:  winget install Microsoft.DotNet.SDK.10

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
#>
param(
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "src\UltimateBackBinds\UltimateBackBinds.csproj"
$out = Join-Path $root "dist\$Runtime"
$installerFiles = Join-Path $root "dist\$Runtime-installer-files"

[xml]$csproj = Get-Content -Raw -Encoding UTF8 $project
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw "No <Version> in $project" }

function Publish-Build([string]$target, [bool]$extractNative) {
    if (Test-Path $target) { Remove-Item -Recurse -Force $target }
    dotnet publish $project `
        -c $Configuration `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        "-p:IncludeNativeLibrariesForSelfExtract=$extractNative" `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none `
        -o $target
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
    # The license and the notices for the embedded .NET runtime travel with every copy.
    foreach ($notice in "LICENSE", "THIRD-PARTY-NOTICES.md") {
        Copy-Item (Join-Path $root $notice) (Join-Path $target $notice)
    }
}

# Portable: one file (native libraries are extracted to the user's temp folder at start).
Publish-Build $out $true
$zip = Join-Path $root "dist\UltimateBackBinds-$Runtime.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip

# Installer files: the native WPF libraries stay beside the exe (required for the elevated logon task).
Publish-Build $installerFiles $false
if (-not (Test-Path (Join-Path $installerFiles "wpfgfx_cor3.dll"))) { throw "Folder build is missing the native WPF libraries" }

$exe = Get-Item (Join-Path $out "UltimateBackBinds.exe")
"Version {0}" -f $version
"Built {0} ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB)
"Zip   {0}" -f $zip
"Files {0}" -f $installerFiles

# dist\SHA256SUMS.txt: "<lowercase hex>  <file name>" per line, LF, no BOM (sha256sum format).
function Write-Checksums([string[]]$files) {
    $lines = foreach ($file in $files) {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash.ToLowerInvariant()
        "{0}  {1}" -f $hash, (Split-Path -Leaf $file)
    }
    $sums = Join-Path $root "dist\SHA256SUMS.txt"
    [System.IO.File]::WriteAllText($sums, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding $false))
    "Sums  {0}" -f $sums
}

$iscc = @(
    (Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

if (-not $iscc) {
    "Setup skipped: Inno Setup 6 not found (winget install JRSoftware.InnoSetup)."
    Write-Checksums @($zip)
    return
}
Get-ChildItem (Join-Path $root "dist") -Filter "UltimateBackBinds-Setup-*.exe" | Remove-Item -Force
& $iscc /Q "/DAppVersion=$version" "/DSourceDir=$installerFiles" "/DOutputDir=$(Join-Path $root 'dist')" (Join-Path $root "installer\UltimateBackBinds.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed ($LASTEXITCODE)" }
$setup = Get-Item (Join-Path $root "dist\UltimateBackBinds-Setup-$version.exe")
"Setup {0} ({1:N1} MB)" -f $setup.FullName, ($setup.Length / 1MB)
Write-Checksums @($setup.FullName, $zip)
