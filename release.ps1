<#
.SYNOPSIS
  Makes a numbered release of Voltage Server (Windows, Mac and Linux) and keeps a copy of each.

.DESCRIPTION
  Targets (one version number for all of them, so they always match):
  - Windows: <Version> in server\VoltageServer\VoltageServer.csproj, builds the server and installer
      -> releases\windows\VoltageServer-Setup-<version>.exe
  - Mac: <Version> in server-mac\VoltageServer.Mac\VoltageServer.Mac.csproj, builds Voltage Server.app
      for Apple silicon and Intel -> releases\mac\VoltageServer-mac-<arch>-<version>.zip
      (not signed yet: on the Mac, run the codesign line from releases\README.md once, or build
      there with server-mac\build-mac.sh, which signs it)
  - Linux: the same program as the Mac one, built for Intel/AMD and ARM with an install script
      -> releases\linux\VoltageServer-linux-<arch>-<version>.tar.gz
  -Target All (the default) = all three. Several can be listed: -Target Windows,Mac.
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
    [ValidateSet('All', 'Windows', 'Mac', 'Linux')][string[]]$Target = @('All')
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root
$utf8 = New-Object System.Text.UTF8Encoding($false)
$csproj = Join-Path $root 'server\VoltageServer\VoltageServer.csproj'
$macProj = Join-Path $root 'server-mac\VoltageServer.Mac\VoltageServer.Mac.csproj'
$setupOut = Join-Path $root "releases\windows\VoltageServer-Setup-$Version.exe"
$macDir = Join-Path $root 'releases\mac'
$linuxDir = Join-Path $root 'releases\linux'
function Test-Target([string[]]$names) { [bool]($Target | Where-Object { $_ -in $names }) }
$doWindows = Test-Target 'All', 'Windows'
$doMac = Test-Target 'All', 'Mac'
$doLinux = Test-Target 'All', 'Linux'

if ($doWindows -and (Test-Path $setupOut)) { throw "Windows $Version already exists ($setupOut). Pick a new version number." }
if ($doMac -and (Get-ChildItem $macDir -Filter "*-$Version.zip" -ErrorAction SilentlyContinue)) { throw "Mac $Version already exists in $macDir. Pick a new version number." }
if ($doLinux -and (Get-ChildItem $linuxDir -Filter "*-$Version.tar.gz" -ErrorAction SilentlyContinue)) { throw "Linux $Version already exists in $linuxDir. Pick a new version number." }
foreach ($d in 'windows', 'mac', 'linux') { New-Item -ItemType Directory -Force (Join-Path $root "releases\$d") | Out-Null }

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
    # Windows marks the entries as made on Windows, and then a Mac may ignore the bits. Say "made on Unix" instead.
    $b = [IO.File]::ReadAllBytes($zipPath)
    $end = $b.Length - 22
    $at = [BitConverter]::ToUInt32($b, $end + 16)
    for ($n = [BitConverter]::ToUInt16($b, $end + 10); $n -gt 0; $n--) {
        if ([BitConverter]::ToUInt32($b, $at) -ne 0x02014b50) { throw "Unexpected zip layout in $zipPath" }
        $b[$at + 5] = 3
        $at += 46 + [BitConverter]::ToUInt16($b, $at + 28) + [BitConverter]::ToUInt16($b, $at + 30) + [BitConverter]::ToUInt16($b, $at + 32)
    }
    [IO.File]::WriteAllBytes($zipPath, $b)
}

# Packs a folder as .tar.gz (ustar) with the Unix permissions Windows tools don't record.
function New-UnixTarGz([string]$sourceDir, [string]$tarPath, [scriptblock]$isExecutable) {
    $ascii = [Text.Encoding]::ASCII
    $base = (Get-Item $sourceDir).Parent.FullName
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $file = [IO.File]::Create($tarPath)
    $out = New-Object IO.Compression.GZipStream($file, [IO.Compression.CompressionLevel]::Optimal)
    try {
        foreach ($f in @(Get-Item $sourceDir) + @(Get-ChildItem $sourceDir -Recurse)) {
            $name = $f.FullName.Substring($base.Length + 1).Replace('\', '/')
            if ($f.PSIsContainer) { $name += '/'; $size = 0; $mode = '0000755'; $type = '5' }
            else { $size = $f.Length; $type = '0'; $mode = if (& $isExecutable $name) { '0000755' } else { '0000644' } }
            if ($name.Length -gt 99) { throw "Path too long for the package: $name" }
            $h = New-Object byte[] 512
            foreach ($field in (0, $name), (100, $mode), (108, '0000000'), (116, '0000000'), (124, [Convert]::ToString($size, 8).PadLeft(11, '0')),
                (136, [Convert]::ToString($now, 8).PadLeft(11, '0')), (148, '        '), (156, $type), (257, 'ustar'), (263, '00'), (265, 'root'), (297, 'root')) {
                $v = $ascii.GetBytes($field[1]); [Array]::Copy($v, 0, $h, $field[0], $v.Length)
            }
            $sum = 0; foreach ($x in $h) { $sum += $x }
            $v = $ascii.GetBytes([Convert]::ToString($sum, 8).PadLeft(6, '0')); [Array]::Copy($v, 0, $h, 148, 6); $h[154] = 0
            $out.Write($h, 0, 512)
            if ($size -gt 0) {
                $b = [IO.File]::ReadAllBytes($f.FullName); $out.Write($b, 0, $b.Length)
                $pad = (512 - $size % 512) % 512; if ($pad) { $out.Write((New-Object byte[] $pad), 0, $pad) }
            }
        }
        $out.Write((New-Object byte[] 1024), 0, 1024)
    } finally { $out.Dispose(); $file.Dispose() }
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

if ($doMac -or $doLinux) {
    $c = [IO.File]::ReadAllText($macProj)
    $c = [regex]::Replace($c, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
    [IO.File]::WriteAllText($macProj, $c, $utf8)
}

if ($doMac) {
    $plist = [IO.File]::ReadAllText((Join-Path $root 'server-mac\Info.plist')).Replace('__VERSION__', $Version)
    foreach ($arch in 'arm64', 'x64') {
        Write-Host "Mac: building Voltage Server $Version for osx-$arch..."
        $stage = Join-Path $root "server-mac\dist\stage-$arch"
        if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
        $pub = Join-Path $stage 'publish'
        dotnet publish server-mac\VoltageServer.Mac -c Release -r "osx-$arch" --self-contained true -p:DebugType=None -o $pub -v q -nologo
        if ($LASTEXITCODE -ne 0) { throw "Mac build failed ($arch)" }
        $app = Join-Path $stage 'Voltage Server.app'
        $contents = Join-Path $app 'Contents'
        New-Item -ItemType Directory -Force (Join-Path $contents 'MacOS'), (Join-Path $contents 'Resources') | Out-Null
        Copy-Item (Join-Path $pub '*') (Join-Path $contents 'MacOS') -Recurse
        Move-Item (Join-Path $contents 'MacOS\seed') (Join-Path $contents 'Resources\seed')
        Copy-Item (Join-Path $root 'server-mac\VoltageServer.Mac\Assets\VoltageServer.icns') (Join-Path $contents 'Resources')
        Copy-Item 'LICENSE', 'THIRD-PARTY-NOTICES.txt' (Join-Path $contents 'Resources')
        Copy-Item 'server-mac\THIRD-PARTY-NOTICES.txt' (Join-Path $contents 'Resources\THIRD-PARTY-NOTICES-window.txt')
        [IO.File]::WriteAllText((Join-Path $contents 'Info.plist'), $plist, $utf8)
        $zipOut = Join-Path $macDir "VoltageServer-mac-$arch-$Version.zip"
        New-UnixZip $app $zipOut { param($n) $n -like '*/Contents/MacOS/*' -and ($n -like '*.dylib' -or $n -like '*/MacOS/VoltageServer' -or $n -like '*/createdump') }
        Remove-Item -Recurse -Force $stage
        $made += $zipOut
    }
}

if ($doLinux) {
    foreach ($arch in 'x64', 'arm64') {
        Write-Host "Linux: building Voltage Server $Version for linux-$arch..."
        $name = "VoltageServer-linux-$arch-$Version"
        $stage = Join-Path $root "server-linux\dist\$name"
        if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
        New-Item -ItemType Directory -Force $stage | Out-Null
        dotnet publish server-mac\VoltageServer.Mac -c Release -r "linux-$arch" --self-contained true -p:DebugType=None -o "$stage\app" -v q -nologo
        if ($LASTEXITCODE -ne 0) { throw "Linux build failed ($arch)" }
        foreach ($f in 'install.sh', 'uninstall.sh') {
            $t = [IO.File]::ReadAllText((Join-Path $root "server-linux\$f")).Replace("`r`n", "`n").Replace('__ARCH__', $arch).Replace('__VERSION__', $Version)
            [IO.File]::WriteAllText("$stage\$f", $t, $utf8)
        }
        Copy-Item 'server-linux\README.md', 'server-linux\voltage-server.png', 'LICENSE', 'THIRD-PARTY-NOTICES.txt' $stage
        Copy-Item 'server-mac\THIRD-PARTY-NOTICES.txt' "$stage\THIRD-PARTY-NOTICES-window.txt"
        $tarOut = Join-Path $linuxDir "$name.tar.gz"
        New-UnixTarGz $stage $tarOut { param($n) $n -like '*.sh' -or $n -like '*/app/VoltageServer' -or $n -like '*/app/createdump' }
        Remove-Item -Recurse -Force $stage
        $made += $tarOut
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
$names = @{ All = 'Voltage Server for Windows, Mac and Linux'; Windows = 'Voltage Server for Windows'; Mac = 'Voltage Server for Mac'; Linux = 'Voltage Server for Linux' }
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
