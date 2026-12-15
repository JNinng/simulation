[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$Workspace = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($Workspace)) {
    $Workspace = Join-Path $repoRoot 'Gsr.sln'
}
elseif (-not [System.IO.Path]::IsPathRooted($Workspace)) {
    $Workspace = Join-Path (Get-Location).Path $Workspace
}
$Workspace = [System.IO.Path]::GetFullPath($Workspace)

if (-not (Test-Path -LiteralPath $Workspace)) {
    [Console]::Error.WriteLine("[verify] workspace not found: $Workspace")
    exit 2
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($null -eq $dotnet) {
    [Console]::Error.WriteLine('[verify] dotnet SDK not found on PATH')
    exit 127
}

function Invoke-DotnetStep {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name,
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    Write-Host ''
    Write-Host "[verify] $Name"
    & dotnet @Arguments
    $status = $LASTEXITCODE
    if ($status -ne 0) {
        [Console]::Error.WriteLine("[verify] FAILED: $Name (exit $status)")
        exit $status
    }
}

Push-Location -LiteralPath $repoRoot
try {
    Invoke-DotnetStep -Name 'restore' -Arguments @('restore', $Workspace)
    Invoke-DotnetStep -Name 'build' -Arguments @('build', $Workspace, '-c', 'Release', '--no-restore')
    Invoke-DotnetStep -Name 'test' -Arguments @('test', $Workspace, '-c', 'Release', '--no-build', '--logger', 'trx;LogFileName=test-results.trx')
    Invoke-DotnetStep -Name 'format' -Arguments @('format', $Workspace, '--verify-no-changes')
}
finally {
    Pop-Location
}

Write-Host ''
Write-Host '[verify] all checks passed'
