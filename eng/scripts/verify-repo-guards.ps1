#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..")
Push-Location $repoRoot
try {
    Write-Host "==> Checking git tracked/unignored files for PHI, DBs, and secrets..." -ForegroundColor Cyan
    $statusPaths = @(git status --porcelain=v1 -uall | ForEach-Object {
        $raw = $_.Substring(3)
        if ($raw -match ' -> ') { ($raw -split ' -> ')[-1].Trim('"') } else { $raw.Trim('"') }
    })
    $candidates = @($statusPaths + @(git ls-files)) | Select-Object -Unique
    $excludedSelf = @(".gitleaks.toml", ".githooks/pre-commit", "eng/scripts/verify-repo-guards.ps1")

    foreach ($relPath in $candidates) {
        if ([string]::IsNullOrWhiteSpace($relPath)) { continue }
        $norm = $relPath -replace '\\', '/'
        if (-not (Test-Path $relPath -PathType Leaf)) { continue }

        if ($norm -notlike "tests/fixtures/synthetic/*" -and $norm -notmatch '(^|/)\.env\.example$') {
            if (
                $norm -match '(?i)\.(pdf|dcm|dicom|hl7|fhir\.json|db|db-wal|db-shm|db-journal|sqlite|sqlite3|pfx|p12|pem|key|kdbx)$' -or
                $norm -match '(?i)\.sqlite-[A-Za-z0-9_-]+$' -or
                $norm -match '(?i)(^|/)(\.env(\..+)?|secrets\.json|appsettings(\.[^/]+)?\.local\.json)$'
            ) {
                throw "Prohibited unignored artifact detected: $norm"
            }
        }

        if ($excludedSelf -contains $norm) { continue }
        $content = [System.IO.File]::ReadAllText((Resolve-Path $relPath))

        $tgMatches = [regex]::Matches($content, '\b[0-9]{8,10}:[A-Za-z0-9_-]{35}\b')
        foreach ($m in $tgMatches) {
            if ($m.Value -cne '000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA') {
                throw "Potential Telegram Bot token found in $norm"
            }
        }

        if ($content -match '\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36,}\b|\bgithub_pat_[A-Za-z0-9_]{80,}\b|\bsk-(?:proj-|ant-)?[A-Za-z0-9_-]{24,}\b|\bAKIA[0-9A-Z]{16}\b|-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----\r?\n[A-Za-z0-9+/=]{32,}') {
            throw "Potential credential or private key found in $norm"
        }

        if ($content -match '(?i)(?:pragma\s+key|sqlcipher[_\s-]*key|db[_\s-]*encryption[_\s-]*key)\s*[:=]\s*[''"][^''"]{12,}[''"]') {
            throw "Potential hardcoded database encryption key found in $norm"
        }

        $rcMatches = [regex]::Matches($content, '\b[0-9]{2}(?:0[1-9]|1[0-2]|2[1-9]|3[0-2]|5[1-9]|6[0-2]|7[1-9]|8[0-2])(?:0[1-9]|[12][0-9]|3[01])\s*/\s*[0-9]{3,4}\b')
        foreach ($m in $rcMatches) {
            if (($m.Value -replace '\s+', '') -notmatch '^[0-9]{6}/0000$') {
                throw "Potential national identifier (Rodne cislo) PHI pattern found in $norm"
            }
        }

        if ($content -match '(?i)(?:rodn[eé]\s*[cč][ií]slo|\br[cč]\s*[:=]|[cč][ií]slo\s*poji[sš]t[eě]nce)\s*[:=]?\s*[0-9]{9,10}\b') {
            throw "Potential slashless national/insurance identifier PHI pattern found in $norm"
        }
    }

    Write-Host "==> Secret & PHI guard scan passed with zero findings." -ForegroundColor Green
}
finally {
    Pop-Location
}
