[CmdletBinding()]
param(
    [string]$GameDirectory,
    [switch]$CheckOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try {
    $repo = Split-Path -Parent $PSScriptRoot
    $package = Join-Path $repo 'client_bridge\package'
    foreach ($name in @('QyokalaConnect.exe', 'QyokalaClientBridge.dll', 'Qyokala.ClientBridge.ini', 'Qyokala.InstalledContent.tsv')) {
        if (-not (Test-Path -LiteralPath (Join-Path $package $name) -PathType Leaf)) {
            throw ('Missing ' + $name + '. Run Build-ClientBridge.cmd first.')
        }
    }
    if ([string]::IsNullOrWhiteSpace($GameDirectory)) {
        $GameDirectory = Read-Host 'Installation directory containing SilverPalaceClient.exe'
    }
    $GameDirectory = $GameDirectory.Trim().Trim('"')
    if ([string]::IsNullOrWhiteSpace($GameDirectory)) { throw 'Game installation directory is required.' }
    $install = (Resolve-Path -LiteralPath $GameDirectory).Path
    $executable = Join-Path $install 'SilverPalace\Binaries\Win64\SilverPalaceClient-Win64-Shipping.exe'
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw 'The selected folder is not the supported Silver Palace installation root.'
    }
    $connector = Join-Path $package 'QyokalaConnect.exe'
    & $connector --check $executable
    if ($LASTEXITCODE -ne 0) { throw 'Client/backend check failed. Read the connector message above.' }
    if ($CheckOnly) {
        Write-Host 'Check complete. No game process was launched or attached.'
        exit 0
    }
    Write-Host 'Open the official launcher with the game closed. Click Start Game once the watcher starts.'
    Write-Host 'Windows may request UAC consent. The watcher waits up to ten minutes.'
    & $connector --watch-official $executable
    if ($LASTEXITCODE -ne 0) { throw 'Client connection failed. Read the connector message and adapter log.' }
    exit 0
} catch {
    Write-Error -ErrorAction Continue $_.Exception.Message
    exit 1
}
