$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\lib.ps1"
& "$PSScriptRoot\data.ps1"
Hide-Taskbar
Write-Host ("screen " + [W]::GetSystemMetrics(0) + "x" + [W]::GetSystemMetrics(1))
# Minimise everything so the desktop is visible.
(New-Object -ComObject Shell.Application).MinimizeAll(); Start-Sleep 2
$exe = Get-ChildItem -Recurse 'src\DesktopOrganizer.UI\bin\Release' -Filter 'DesktopOrganizer.UI.exe' | Select-Object -First 1
$p = Start-Process -FilePath $exe.FullName -PassThru
Start-Sleep 12
Get-Process SystemProperties* -ErrorAction SilentlyContinue | Stop-Process -Force
[W]::CloseTitled('System Properties'); [W]::CloseTitled('Performance Options')
Write-Host ('closed: ' + [W]::CloseForeign([uint32]$p.Id)); Start-Sleep 3
Write-Host ('closed again: ' + [W]::CloseForeign([uint32]$p.Id)); Start-Sleep 2
$steps = Get-Content "$PSScriptRoot\steps.json" -Raw | ConvertFrom-Json
Run-Steps $steps
[W]::Shot((Join-Path $Out 'zz-last.png'), [W]::GetSystemMetrics(0), [W]::GetSystemMetrics(1))
Get-ChildItem (Join-Path $env:LOCALAPPDATA 'DesktopOrganizer') -Recurse -Filter *.log | ForEach-Object { Copy-Item $_.FullName $Out }
