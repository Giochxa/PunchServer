param(
    [string]$BaseUrl = "http://localhost:5067",
    [string[]]$Paths = @(
        "/",
        "/Home/Calendar",
        "/Reports/MonthlyPunchReport",
        "/Variance",
        "/HourAdjustments",
        "/Charts",
        "/Settings?activeTab=systemhealth"
    )
)

$ErrorActionPreference = "Stop"
$failures = 0

foreach ($path in $Paths) {
    $url = $BaseUrl.TrimEnd("/") + $path
    try {
        $response = Invoke-WebRequest -Uri $url -UseBasicParsing -ErrorAction Stop
        if ($response.StatusCode -ge 400) {
            throw "HTTP $($response.StatusCode)"
        }

        Write-Host "[OK] $url -> HTTP $($response.StatusCode)"
    }
    catch {
        $response = $_.Exception.Response
        if ($response -and ($response.StatusCode.value__ -eq 302 -or $response.StatusCode.value__ -eq 401)) {
            Write-Host "[AUTH] $url -> HTTP $($response.StatusCode.value__) (login required)"
            continue
        }

        $failures++
        Write-Host "[FAIL] $url -> $($_.Exception.Message)" -ForegroundColor Red
    }
}

if ($failures -gt 0) {
    Write-Host ""
    Write-Host "$failures smoke check(s) failed." -ForegroundColor Red
    exit 1
}

Write-Host ""
Write-Host "Smoke checks passed." -ForegroundColor Green
