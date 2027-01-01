# Build all distributables:
#   dist\                         published app (self-contained, win-x64)
#   Yomi-<ver>-win-x64.zip        portable: 启动 Yomi.cmd + app\ + docs
#   Yomi-Setup-<ver>.exe          installer: pick directory, desktop shortcut, run after install
#
# Usage (PowerShell 5.1, from the repo root):
#   powershell -ExecutionPolicy Bypass -File tools\pack.ps1
#   powershell -ExecutionPolicy Bypass -File tools\pack.ps1 -SkipPublish
#
# This file is ASCII-only on purpose: PowerShell 5.1 reads .ps1 files without a
# byte-order mark as ANSI, which garbles non-ASCII text and breaks parsing.

param(
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $env:USERPROFILE ".local\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

$version = ([xml](Get-Content (Join-Path $root "src\Yomi\Yomi.csproj"))).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
$folderName = "Yomi-$version-win-x64"
$portableZip = Join-Path $root "$folderName.zip"
$setupExe = Join-Path $root "Yomi-Setup-$version.exe"
$dist = Join-Path $root "dist"
$build = Join-Path $root "build"
$stage = Join-Path $build $folderName
$payloadSource = Join-Path $build "payload"
$payloadZip = Join-Path $build "payload.zip"

Write-Host "== version $version"

if (-not $SkipPublish) {
    Write-Host "== publish app (self-contained, win-x64)"
    & $dotnet publish (Join-Path $root "src\Yomi\Yomi.csproj") -c Release -r win-x64 --self-contained true -o $dist
    if ($LASTEXITCODE -ne 0) { throw "publish failed" }
}
if (-not (Test-Path (Join-Path $dist "Yomi.exe"))) { throw "dist\Yomi.exe is missing; run without -SkipPublish first" }

# ---- file list embedded in the uninstaller ----
# Fallback when the manifest in the install directory is missing: uninstall
# must still delete only Yomi's own files, never other files in a shared folder.
if (-not (Test-Path $build)) { New-Item -ItemType Directory -Path $build | Out-Null }
$installedList = Join-Path $build "installed-files.txt"
$listFiles = @(Get-ChildItem $dist -Recurse -File | ForEach-Object {
    $_.FullName.Substring($dist.Length + 1).Replace('\', '/')
})
$listFiles += "LICENSE"
$listFiles += @(Get-ChildItem (Join-Path $root "tools\dist") -File -Filter *.txt | ForEach-Object { $_.Name })
[System.IO.File]::WriteAllLines($installedList, ($listFiles | Sort-Object -Unique),
    (New-Object System.Text.UTF8Encoding($false)))

# ---- uninstaller (tiny .NET Framework exe, shipped inside the install dir) ----
Write-Host "== build uninstaller"
$uninstOut = Join-Path $build "uninst"
& $dotnet build (Join-Path $root "src\Yomi.Uninstall\Yomi.Uninstall.csproj") -c Release `
    -p:Version=$version -p:FileVersion="$version.0" -p:InformationalVersion=$version -o $uninstOut
if ($LASTEXITCODE -ne 0) { throw "uninstaller build failed" }
$uninstExe = Join-Path $uninstOut "uninst.exe"
if (-not (Test-Path $uninstExe)) { throw "uninst.exe was not produced" }

# ---- payload: what the installer unpacks into the chosen directory ----
Write-Host "== assemble payload"
if (Test-Path $payloadSource) { Remove-Item $payloadSource -Recurse -Force }
New-Item -ItemType Directory -Path $payloadSource | Out-Null
Copy-Item (Join-Path $dist "*") $payloadSource -Recurse -Force
Copy-Item (Join-Path $root "LICENSE") $payloadSource -Force
Get-ChildItem (Join-Path $root "tools\dist") -File -Filter *.txt | Copy-Item -Destination $payloadSource -Force

Get-ChildItem $payloadSource -File -Filter *.txt | ForEach-Object {
    [System.IO.File]::WriteAllText(
        $_.FullName,
        [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8),
        (New-Object System.Text.UTF8Encoding($true)))
}

if (Test-Path $payloadZip) { Remove-Item $payloadZip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $payloadSource, $payloadZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false,
    [System.Text.Encoding]::UTF8)

# ---- installer ----
Write-Host "== build installer"
$setupOut = Join-Path $build "setup"
& $dotnet build (Join-Path $root "src\Yomi.Setup\Yomi.Setup.csproj") -c Release `
    -p:Version=$version -p:FileVersion="$version.0" -p:InformationalVersion=$version `
    -p:PayloadZip="$payloadZip" -p:UninstallerExe="$uninstExe" -o $setupOut
if ($LASTEXITCODE -ne 0) { throw "installer build failed" }
if (Test-Path $setupExe) { Remove-Item $setupExe -Force }
Copy-Item (Join-Path $setupOut "YomiSetup.exe") $setupExe -Force

# ---- portable zip ----
Write-Host "== assemble portable folder"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage "app") | Out-Null
Copy-Item (Join-Path $dist "*") (Join-Path $stage "app") -Recurse -Force
Get-ChildItem (Join-Path $root "tools\dist") -File | Copy-Item -Destination $stage -Force
Copy-Item (Join-Path $root "LICENSE") $stage -Force
Get-ChildItem $stage -File -Filter *.txt | ForEach-Object {
    [System.IO.File]::WriteAllText(
        $_.FullName,
        [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8),
        (New-Object System.Text.UTF8Encoding($true)))
}

Write-Host "== zip -> $portableZip"
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stage, $portableZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $true,
    [System.Text.Encoding]::UTF8)

foreach ($file in @($portableZip, $setupExe))
{
    $info = Get-Item $file
    Write-Host ("   {0}  {1:N1} MB" -f $info.Name, ($info.Length / 1MB))
}

# Checksums for the release page: anyone can verify a download.
$sums = Join-Path $root "SHA256SUMS.txt"
$lines = foreach ($file in @($setupExe, $portableZip))
{
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path $file -Leaf)"
}
[System.IO.File]::WriteAllText($sums, (($lines -join "`r`n") + "`r`n"),
    (New-Object System.Text.UTF8Encoding($false)))
Write-Host "== checksums -> $sums"
$lines | ForEach-Object { Write-Host "   $_" }
