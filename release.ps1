<#
.SYNOPSIS
  Makes a numbered release of Voltage Server (Windows and Mac) and keeps a copy of each.

.DESCRIPTION
  Targets (one version number for both servers, so they always match):
  - Windows: <Version> in server\VoltageServer\VoltageServer.csproj, builds the server and installer
      -> releases\windows\VoltageServer-Setup-<version>.exe
  - Mac: <Version> in server-mac\VoltageServer.Mac\VoltageServer.Mac.csproj, builds Voltage Server.app
      for Apple silicon and Intel -> releases\mac\VoltageServer-mac-<arch>-<version>.zip
      (not signed yet: on the Mac, run the codesign line from releases\README.md once, or build
      there with server-mac\build-mac.sh, which signs it)
  -Target All (the default) = both. Several can be listed: -Target Windows,Mac.
  Checksums go to releases\SHA256SUMS.txt and an entry to CHANGELOG.md.
  An existing version is never overwritten, so every earlier release stays available.
  The Android and iPhone apps are a separate project with their own release script.

.EXAMPLE
  & .\release.ps1 -Version 1.15.0 -Notes "New backup options"

.EXAMPLE
  & .\release.ps1 -Version 1.15.1 -Target Mac -Notes "Fixed the menu bar icon"
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string[]]$Notes = @(),
    [ValidateSet('All', 'Windows', 'Mac')][string[]]$Target = @('All')
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root
$utf8 = New-Object System.Text.UTF8Encoding($false)
$csproj = Join-Path $root 'server\VoltageServer\VoltageServer.csproj'
$macProj = Join-Path $root 'server-mac\VoltageServer.Mac\VoltageServer.Mac.csproj'
$setupOut = Join-Path $root "releases\windows\VoltageServer-Setup-$Version.exe"
$macDir = Join-Path $root 'releases\mac'
function Test-Target([string[]]$names) { [bool]($Target | Where-Object { $_ -in $names }) }
$doWindows = Test-Target 'All', 'Windows'
$doMac = Test-Target 'All', 'Mac'

if ($doWindows -and (Test-Path $setupOut)) { throw "Windows $Version already exists ($setupOut). Pick a new version number." }
if ($doMac -and (Get-ChildItem $macDir -Filter "*-$Version.zip" -ErrorAction SilentlyContinue)) { throw "Mac $Version already exists in $macDir. Pick a new version number." }
foreach ($d in 'windows', 'mac') { New-Item -ItemType Directory -Force (Join-Path $root "releases\$d") | Out-Null }

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

# Zips a folder so macOS keeps the executable bits (Windows tools don't record them).
function New-UnixZip([string]$sourceDir, [string]$zipPath, [scriptblock]$isExecutable) {
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        $base = (Get-Item $sourceDir).Parent.FullName
        foreach ($f in Get-ChildItem $sourceDir -Recurse -File) {
            $name = $f.FullName.Substring($base.Length + 1).Replace('\', '/')
            $entry = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $name, 'Optimal')
            $mode = if (& $isExecutable $name) { 0x81ED } else { 0x81A4 }   # regular file, 0755 / 0644
            $entry.ExternalAttributes = $mode -shl 16
        }
    } finally { $zip.Dispose() }
}

$made = @()

if ($doWindows) {
    $c = [IO.File]::ReadAllText($csproj)
    $c = [regex]::Replace($c, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
    [IO.File]::WriteAllText($csproj, $c, $utf8)
    # The published exe can't be replaced while it runs (it may be hidden in the tray).
    $running = Get-Process VoltageServer -ErrorAction SilentlyContinue | Where-Object { $_.Path -like (Join-Path $root 'server\publish\*') }
    if ($running) { Write-Host 'Stopping Voltage Server (server\publish) for the build...'; $running | Stop-Process; Start-Sleep 2 }
    Write-Host "Windows: building Voltage Server $Version..."
    # Start from an empty folder, so nothing from an older build (like the old drink photos) ends up in the installer.
    if (Test-Path 'server\publish') { Remove-Item -Recurse -Force 'server\publish' }
    # One EXE with everything in it, built like Build-Exe.ps1 does.
    dotnet publish server\VoltageServer -c Release -r win-x64 --self-contained true -p:PublishRuntimeIdentifier=win-x64 -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o server\publish -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw 'Server build failed' }
    & "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" /Q "/DAppVersion=$Version" installer\VoltageServer.iss
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
    Copy-Item "installer\Output\VoltageServer-Setup-$Version.exe" $setupOut
    $made += $setupOut
    if ($running) { Start-Process (Join-Path $root 'server\publish\VoltageServer.exe'); Write-Host 'Voltage Server restarted.' }
}

if ($doMac) {
    $c = [IO.File]::ReadAllText($macProj)
    $c = [regex]::Replace($c, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
    [IO.File]::WriteAllText($macProj, $c, $utf8)
    $plist = [IO.File]::ReadAllText((Join-Path $root 'server-mac\Info.plist')).Replace('__VERSION__', $Version)
    foreach ($arch in 'arm64', 'x64') {
        Write-Host "Mac: building Voltage Server $Version for osx-$arch..."
        $stage = Join-Path $root "server-mac\dist\stage-$arch"
        if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
        $pub = Join-Path $stage 'publish'
        dotnet publish server-mac\VoltageServer.Mac -c Release -r "osx-$arch" --self-contained true -o $pub -v q -nologo
        if ($LASTEXITCODE -ne 0) { throw "Mac build failed ($arch)" }
        $app = Join-Path $stage 'Voltage Server.app'
        $contents = Join-Path $app 'Contents'
        New-Item -ItemType Directory -Force (Join-Path $contents 'MacOS'), (Join-Path $contents 'Resources') | Out-Null
        Copy-Item (Join-Path $pub '*') (Join-Path $contents 'MacOS') -Recurse
        Move-Item (Join-Path $contents 'MacOS\seed') (Join-Path $contents 'Resources\seed')
        Copy-Item (Join-Path $root 'server-mac\VoltageServer.Mac\Assets\VoltageServer.icns') (Join-Path $contents 'Resources')
        [IO.File]::WriteAllText((Join-Path $contents 'Info.plist'), $plist, $utf8)
        $zipOut = Join-Path $macDir "VoltageServer-mac-$arch-$Version.zip"
        New-UnixZip $app $zipOut { param($n) $n -like '*/Contents/MacOS/*' -and ($n -like '*.dylib' -or $n -like '*/MacOS/VoltageServer' -or $n -like '*/createdump') }
        Remove-Item -Recurse -Force $stage
        $made += $zipOut
    }
}

# Checksums, so a copy can be checked later.
$sums = Join-Path $root 'releases\SHA256SUMS.txt'
foreach ($f in $made) {
    $h = (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant()
    Add-Content $sums "$h  $($f.Substring((Join-Path $root 'releases\').Length).Replace('\', '/'))" -Encoding utf8
}

# Changelog entry (newest first, under the title).
$log = Join-Path $root 'CHANGELOG.md'
$names = @{ All = 'Voltage Server for Windows and Mac'; Windows = 'Voltage Server for Windows'; Mac = 'Voltage Server for Mac' }
$what = ($Target | ForEach-Object { $names[$_] }) -join ' + '
$entry = "## $Version $([char]0x2014) $(Get-Date -Format 'yyyy-MM-dd') ($what)`n" +
    $(if ($Notes.Count) { ($Notes | ForEach-Object { "- $_" }) -join "`n" } else { '- (no notes)' }) + "`n`n"
$text = if (Test-Path $log) { [IO.File]::ReadAllText($log) } else { "# Changelog`n`n" }
$i = $text.IndexOf("`n## ")
$text = if ($i -ge 0) { $text.Insert($i + 1, $entry) } else { $text.TrimEnd() + "`n`n" + $entry }
[IO.File]::WriteAllText($log, $text, $utf8)

Write-Host ''
Write-Host "Release $Version done:"
$made | ForEach-Object { Write-Host "  $_  ($([Math]::Round((Get-Item $_).Length / 1MB, 1)) MB)" }
