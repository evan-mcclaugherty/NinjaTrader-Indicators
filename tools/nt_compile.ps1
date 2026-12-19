# nt_compile.ps1 — compile NinjaScript by sending F5 to the NinjaScript Editor, then reload the chart tabs.
# NinjaTrader does not compile on external saves; it must be told. Success = NinjaTrader.Custom.dll is rewritten.
# Usage:  powershell -NoProfile -ExecutionPolicy Bypass -File nt_compile.ps1 [-NoReload] [-Tabs 2]
param([switch]$NoReload, [int]$Tabs = 2, [int]$TimeoutSec = 120)

$dll = Join-Path $env:USERPROFILE "Documents\NinjaTrader 8\bin\Custom\NinjaTrader.Custom.dll"
$proc = Get-Process NinjaTrader -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $proc) { Write-Output "NinjaTrader is not running"; exit 2 }

$wsh = New-Object -ComObject WScript.Shell
if (-not $wsh.AppActivate("NinjaScript Editor")) {
    Write-Output "No NinjaScript Editor window. Open one in NinjaTrader (New > NinjaScript Editor) and leave it open."
    exit 3
}
$before = (Get-Item $dll).LastWriteTime
Start-Sleep -Milliseconds 700
$wsh.SendKeys("{F5}")
$deadline = (Get-Date).AddSeconds($TimeoutSec)
do { Start-Sleep -Seconds 2; $after = (Get-Item $dll).LastWriteTime } while ($after -eq $before -and (Get-Date) -lt $deadline)
if ($after -eq $before) {
    Write-Output "COMPILE FAILED or no rebuild within $TimeoutSec s (assembly still $before). Check the editor's error list; export errors.csv if needed."
    exit 1
}
Write-Output "Compiled OK at $after"

if (-not $NoReload) {
    $charts = Get-Process NinjaTrader | ForEach-Object { $_.MainWindowTitle } | Where-Object { $_ -like 'Chart*' }
    if ($wsh.AppActivate("Chart - ")) {
        for ($i = 0; $i -lt $Tabs; $i++) {
            Start-Sleep -Milliseconds 600
            $wsh.SendKeys("{F5}")           # Reload NinjaScript on the active tab
            Start-Sleep -Milliseconds 1500
            if ($Tabs -gt 1) { $wsh.SendKeys("^{TAB}") }   # next tab
        }
        Write-Output "Reloaded NinjaScript on $Tabs chart tab(s)"
    } else {
        Write-Output "No chart window found to reload"
    }
}
exit 0
