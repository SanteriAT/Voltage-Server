# Pack a finished VoltageServer.exe into VoltageServer-Setup-<version>.exe (needs Inno Setup 6).
param(
    [string]$ServerExe = (Join-Path (Split-Path $PSScriptRoot) 'VoltageServer.exe'),
    [string]$OutputDir = (Split-Path $PSScriptRoot)
)
$ErrorActionPreference = 'Stop'
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it from https://jrsoftware.org/isinfo.php' }
$ServerExe = (Resolve-Path -LiteralPath $ServerExe).Path
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path
$version = (Get-Item -LiteralPath $ServerExe).VersionInfo.ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Unexpected version '$version' in $ServerExe" }
& $iscc /Q "/DServerExe=$ServerExe" "/DAppVersion=$version" "/O$OutputDir" (Join-Path $PSScriptRoot 'installer\VoltageServer.iss')
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $OutputDir "VoltageServer-Setup-$version.exe")
