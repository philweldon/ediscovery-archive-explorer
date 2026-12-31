<#
  Builds, tests and packages eDiscovery Archive Explorer on Windows.
  Needs: .NET 10 SDK, and NSIS 3 (makensis) for the installer. No package downloads: every library is in lib\.

    .\build.ps1                                   build, test, create dist\app
    .\build.ps1 -Installer                        also create the installer
    .\build.ps1 -Installer -LocalDbMsi C:\x\SqlLocalDB.msi   bundle SQL Server LocalDB for fully offline setup
    .\build.ps1 -Msix                             also create the Microsoft Store package (needs makeappx from the Windows SDK)
    .\build.ps1 -SelfTest                         also restore a real four-part .bak on this PC (needs LocalDB)
#>
param([switch]$Installer, [string]$LocalDbMsi, [switch]$SelfTest, [switch]$Msix, [string]$MakeAppx = "makeappx", [string]$MakeNsis = "makensis")
$ErrorActionPreference = "Stop"; Set-Location $PSScriptRoot
function Run { & $args[0] $args[1..($args.Length-1)]; if ($LASTEXITCODE) { throw "$($args[0]) failed ($LASTEXITCODE)" } }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"
Run dotnet build tests\ArmExplorer.Tests\ArmExplorer.Tests.csproj -c Release --nologo
Run dotnet tests\ArmExplorer.Tests\bin\Release\net10.0\ArmExplorer.Tests.dll

$app = "dist\app"; if (Test-Path dist) { Remove-Item dist -Recurse -Force }; New-Item $app -ItemType Directory | Out-Null
# "publish", not "build": only publish writes the private runtime location into the .exe launchers.
Run dotnet publish src\ArmExplorer.App\ArmExplorer.App.csproj -c Release --nologo -o $app
Run dotnet publish src\ArmExplorer.Cli\ArmExplorer.Cli.csproj -c Release -r win-x64 --self-contained false --nologo -o $app
Remove-Item $app\*.pdb, $app\*.so -ErrorAction SilentlyContinue

# Private copy of the .NET runtime this SDK carries, so the target PC needs no .NET installation.
$root = Split-Path (Get-Command dotnet).Source
foreach ($fw in "Microsoft.NETCore.App", "Microsoft.WindowsDesktop.App") {
  $v = Get-ChildItem "$root\shared\$fw" -Directory | Where-Object Name -match '^10\.\d+\.\d+$' | Sort-Object { [version]$_.Name } | Select-Object -Last 1
  if (-not $v) { throw "$fw 10.x runtime not found under $root" }
  New-Item "$app\runtime\shared\$fw" -ItemType Directory -Force | Out-Null; Copy-Item $v.FullName "$app\runtime\shared\$fw" -Recurse
}
$fxr = Get-ChildItem "$root\host\fxr" -Directory | Where-Object Name -match '^10\.\d+\.\d+$' | Sort-Object { [version]$_.Name } | Select-Object -Last 1
New-Item "$app\runtime\host\fxr" -ItemType Directory -Force | Out-Null; Copy-Item $fxr.FullName "$app\runtime\host\fxr" -Recurse; Copy-Item "$root\dotnet.exe" "$app\runtime"
Copy-Item licenses $app -Recurse; Copy-Item LICENSE, PRIVACY.md $app; Copy-Item docs\USER_GUIDE.md, docs\LICENSES.md $app

if ($LocalDbMsi) {
  $sig = Get-AuthenticodeSignature $LocalDbMsi
  if ($sig.Status -ne "Valid" -or $sig.SignerCertificate.Subject -notmatch "O=Microsoft Corporation") { throw "$LocalDbMsi is not validly signed by Microsoft" }
  New-Item "$app\redist" -ItemType Directory -Force | Out-Null; Copy-Item $LocalDbMsi "$app\redist\SqlLocalDB.msi"
}
if ($SelfTest) { Run "$app\runtime\dotnet.exe" "$app\eDiscoveryArchiveExplorerCli.dll" selftest }
if ($Installer) { Run $MakeNsis "/DAPPDIR=..\dist\app" "/DOUTDIR=..\dist" installer\installer.nsi }
if ($Msix) { Copy-Item $app dist\msix -Recurse; Remove-Item dist\msix\eDiscoveryArchiveExplorerCli.*, dist\msix\redist -Recurse -ErrorAction SilentlyContinue; Copy-Item packaging\* dist\msix -Recurse; Run $MakeAppx pack /d dist\msix /p dist\eDiscoveryArchiveExplorer-2.1.1.msix /o }
Get-ChildItem dist -File | Get-FileHash -Algorithm SHA256 | Format-List Path, Hash
