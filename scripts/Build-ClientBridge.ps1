[CmdletBinding()]
param([string]$Generator)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-BuildTool {
    param([string]$Tool, [string[]]$ToolArguments)
    & $Tool @ToolArguments
    if ($LASTEXITCODE -ne 0) { throw ('Build tool failed with exit code ' + $LASTEXITCODE) }
}

try {
    $repo = Split-Path -Parent $PSScriptRoot
    $source = Join-Path $repo 'client_bridge'
    $build = Join-Path $source 'build'
    $package = Join-Path $source 'package'
    $cmake = $null
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($visualStudio)) {
            $bundledCmake = Join-Path $visualStudio 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
            if (Test-Path -LiteralPath $bundledCmake -PathType Leaf) { $cmake = $bundledCmake }
        }
    }
    if (-not $cmake) {
        $cmakeCommand = Get-Command cmake.exe -ErrorAction SilentlyContinue
        if (-not $cmakeCommand) { throw 'Install Visual Studio C++ x64 build tools and CMake first.' }
        $cmake = $cmakeCommand.Source
    }
    $ctest = Join-Path (Split-Path -Parent $cmake) 'ctest.exe'
    if (-not (Test-Path -LiteralPath $ctest -PathType Leaf)) { throw 'CTest was not found beside CMake.' }
    $configure = @('-S', $source, '-B', $build, '-A', 'x64')
    if ($Generator) { $configure += @('-G', $Generator) }
    Invoke-BuildTool $cmake $configure
    Invoke-BuildTool $cmake @('--build', $build, '--config', 'Release')
    Invoke-BuildTool $ctest @('--test-dir', $build, '-C', 'Release', '--output-on-failure')
    Invoke-BuildTool $cmake @('--install', $build, '--config', 'Release', '--prefix', $package)
    Write-Host ('Client package ready: ' + $package)
    Write-Host 'Start the backend and official launcher, then run Start-Private-Client.cmd.'
    exit 0
} catch {
    Write-Error -ErrorAction Continue $_.Exception.Message
    exit 1
}
