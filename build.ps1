param(
    [switch]$NoLaunch,   # build + deploy only
    [switch]$Log         # print relevant log lines from the last run, then continue
)

$g       = "D:\SteamLibrary\steamapps\common\Schedule I"
$appId   = 3164500                      # Schedule I Steam AppID (from your log)
$dllName = "HL1Movement.dll"

# Show last run's log lines first (useful right after closing the game)
if ($Log -and (Test-Path "$g\MelonLoader\Latest.log")) {
    Write-Host "`n--- Latest.log (filtered) ---" -ForegroundColor Cyan
    Select-String -Path "$g\MelonLoader\Latest.log" -Pattern "HL1|Patched|Error|Exception" |
        ForEach-Object { $_.Line }
    Write-Host "-----------------------------`n" -ForegroundColor Cyan
}

# 1) Close the game so the DLL isn't locked
Get-Process "Schedule I" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

# 2) Build
Set-Location $PSScriptRoot
Remove-Item -Recurse -Force obj,bin -ErrorAction SilentlyContinue
$out = dotnet build -c Release 2>&1
$errors = $out | Select-String "error" | ForEach-Object { $_.Line } | Sort-Object -Unique

$dll = Join-Path $PSScriptRoot "bin\Release\net6.0\$dllName"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $dll)) {
    Write-Host "`nBUILD FAILED" -ForegroundColor Red
    $errors | ForEach-Object { Write-Host $_ }
    exit 1
}
Write-Host "Build OK" -ForegroundColor Green

# 3) Deploy
Copy-Item $dll "$g\Mods\$dllName" -Force
Write-Host "Deployed to $g\Mods" -ForegroundColor Green

# 4) Launch through Steam
if (-not $NoLaunch) {
    Write-Host "Launching Schedule I..." -ForegroundColor Cyan
    Start-Process "steam://rungameid/$appId"
}
