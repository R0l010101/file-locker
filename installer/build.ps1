<#
  Builds the File Locker release files into bin\installer:
    FileLocker-Setup-<version>.exe        installer (per user, no admin, no .NET needed)
    FileLocker-<version>-win-x64.zip      portable copy (unzip and run FileLocker.exe)

  The version comes from <Version> in FileLocker.csproj.

  Needs the .NET 10 SDK and Inno Setup 6.3+ (ISCC.exe). ISCC is found from -Iscc,
  the ISCC environment variable, PATH, or the usual install folders.

    powershell -ExecutionPolicy Bypass -File installer\build.ps1
#>
param([string]$Iscc)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$version = ([xml](Get-Content FileLocker.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'No <Version> found in FileLocker.csproj.' }

if (-not $Iscc) { $Iscc = $env:ISCC }
if (-not $Iscc) { $Iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source }
if (-not $Iscc) {
    $Iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
              "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
              "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
              "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
              "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
              "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw 'ISCC.exe (Inno Setup) not found. Install Inno Setup or pass -Iscc <path>.' }

$publish = 'bin\publish\win-x64'
$outDir  = 'bin\installer'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
New-Item -ItemType Directory -Force $outDir | Out-Null

Write-Host "Publishing File Locker $version (self-contained, win-x64)..."
dotnet publish -c Release -r win-x64 --self-contained true -p:DebugType=none -o $publish
if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)." }

Write-Host 'Building installer...'
& $Iscc /Q "/DAppVersion=$version" installer\FileLocker.iss
if ($LASTEXITCODE) { throw "ISCC failed ($LASTEXITCODE)." }

Write-Host 'Building portable zip...'
$zip = "$outDir\FileLocker-$version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
Copy-Item README.md $publish
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory((Resolve-Path $publish), (Join-Path $root $zip), 'Optimal', $false)

Get-ChildItem $outDir -File | Where-Object Name -like "*$version*" | ForEach-Object {
    '{0}  {1:N1} MB  SHA256 {2}' -f $_.Name, ($_.Length / 1MB), (Get-FileHash $_.FullName).Hash
}
