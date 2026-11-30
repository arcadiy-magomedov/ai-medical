#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
Push-Location $repoRoot
try {
    git config core.hooksPath .githooks
    Write-Host "Configured git core.hooksPath -> .githooks" -ForegroundColor Green
}
finally {
    Pop-Location
}
