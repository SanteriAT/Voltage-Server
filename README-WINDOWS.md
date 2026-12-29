# Windows-version kääntäminen

Tarvitset .NET SDK 11.0.101:n. PowerShell-komento `.\Build-Exe.ps1` luo tiedoston `out\win-x64\VoltageServer.exe`, joka sisältää .NET-ajoympäristön, juomalistan, kuvaohjeen ja lisenssit. NuGet-paketit on lukittu tiedostoissa `packages.lock.json`.

SDK antaa varoituksen NETSDK1244, koska `IncludeAllContentForSelfExtract` on tarkoituksella käytössä. WPF:n DirectWriteForwarder.dll tarvitsee tässä .NET-versiossa purkamisen levylle. Katso myös [SDK:n virheraportti](https://github.com/dotnet/sdk/issues/57465).

Valmiin EXE:n voi tarkistaa avaamatta omia tietoja ja käynnistämättä palvelinta. Paluuarvo 0 tarkoittaa onnistumista.

```powershell
$check = Start-Process -FilePath .\out\win-x64\VoltageServer.exe -ArgumentList '--self-test' -Wait -PassThru
$check.ExitCode
```

Vaihe 10 tarkistaa tilapäiskansion, 11 upotetut ohjeet ja lisenssit, 12 juomalistan, 13 QR-koodin, 14 pääikkunan latauksen ja 15 asettelun.

## Asennusohjelma

`.\Build-Installer.ps1` pakkaa valmiin `VoltageServer.exe`-tiedoston (oletuksena `source`-kansion yläkansiosta) asennusohjelmaksi. Se vaatii [Inno Setup 6:n](https://jrsoftware.org/isinfo.php). Itse käännetyn EXE:n voi antaa parametrilla `-ServerExe .\out\win-x64\VoltageServer.exe`.
