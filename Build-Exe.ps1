# Build the Windows x64 desktop server as a single EXE.
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet restore server/VoltageServer/VoltageServer.csproj -p:RuntimeIdentifier=win-x64 -p:PublishRuntimeIdentifier=win-x64 -p:SelfContained=true -p:PublishSingleFile=true -p:RestorePackagesWithLockFile=true -m:1 --disable-build-servers --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
    dotnet publish server/VoltageServer/VoltageServer.csproj --no-restore -c Release -r win-x64 --self-contained true -p:PublishRuntimeIdentifier=win-x64 -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -m:1 --disable-build-servers -o ./out/win-x64
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }
    Get-FileHash -Algorithm SHA256 -LiteralPath ./out/win-x64/VoltageServer.exe
}
finally {
    Pop-Location
}
