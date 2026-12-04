param(
    [string]$EnvFile = ".\.env.playwright",
    [switch]$Install
)

$ErrorActionPreference = "Stop"

function Read-EnvFile {
    param([string]$Path)

    if (-not (Test-Path $Path)) {
        return
    }

    Get-Content $Path | ForEach-Object {
        $line = $_.Trim()
        if (-not $line -or $line.StartsWith("#") -or -not $line.Contains("=")) {
            return
        }

        $name, $value = $line.Split("=", 2)
        [Environment]::SetEnvironmentVariable($name.Trim(), $value.Trim(), "Process")
    }
}

Read-EnvFile -Path $EnvFile

if (-not (Get-Command node -ErrorAction SilentlyContinue)) {
    Write-Host "Node.js is required for Playwright smoke tests." -ForegroundColor Yellow
    Write-Host "Install Node.js LTS, reopen PowerShell, then run this command again."
    exit 1
}

if (-not (Get-Command npm -ErrorAction SilentlyContinue)) {
    Write-Host "npm is required for Playwright smoke tests." -ForegroundColor Yellow
    exit 1
}

if (-not $env:PUNCHSERVER_BASE_URL) {
    $env:PUNCHSERVER_BASE_URL = "http://localhost:5067"
}

try {
    Invoke-WebRequest -Uri ($env:PUNCHSERVER_BASE_URL.TrimEnd("/") + "/Account/Login") -UseBasicParsing -TimeoutSec 5 -ErrorAction Stop | Out-Null
}
catch {
    Write-Host "PunchServer is not reachable at $env:PUNCHSERVER_BASE_URL." -ForegroundColor Yellow
    Write-Host "Start the app first in another PowerShell window, for example:"
    Write-Host "  dotnet run"
    Write-Host ""
    Write-Host "If you are testing live/VM, set PUNCHSERVER_BASE_URL in .env.playwright, for example:"
    Write-Host "  PUNCHSERVER_BASE_URL=https://clockit"
    exit 1
}

if (-not $env:PUNCHSERVER_PERSONAL_ID -or -not $env:PUNCHSERVER_PASSWORD) {
    Write-Host "Set login credentials before running Playwright smoke tests." -ForegroundColor Yellow
    Write-Host "Copy .env.playwright.example to .env.playwright and fill:"
    Write-Host "  PUNCHSERVER_BASE_URL"
    Write-Host "  PUNCHSERVER_PERSONAL_ID"
    Write-Host "  PUNCHSERVER_PASSWORD"
    exit 1
}

if ($Install -or -not (Test-Path ".\node_modules\@playwright\test")) {
    npm install
    npx playwright install chromium
}

npm run smoke:ui
