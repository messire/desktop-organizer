$ErrorActionPreference = 'Stop'
foreach ($d in 'C:\Demo\Work\Projects','C:\Demo\Work\Clients','C:\Demo\Work\Archive','C:\Demo\Tools','C:\Demo\Games','C:\Demo\Inbox','C:\Demo\Downloads') { New-Item -ItemType Directory -Force $d | Out-Null }
foreach ($f in 'Q4 plan.docx','Budget 2026.xlsx','Contract.pdf','notes.txt','assets.zip','diagram.png') { Set-Content "C:\Demo\Work\$f" 'x' }
foreach ($f in 'Review notes.docx','Spec v2.pdf') { Set-Content "C:\Demo\Inbox\$f" 'x' }
foreach ($f in 'setup-1.0.zip','invoice-1123.pdf','screenshot 01.png','screenshot 02.png','CV_draft.docx','readme.txt','report-nov.xlsx') { Set-Content "C:\Demo\Downloads\$f" 'x' }
$ws = New-Object -ComObject WScript.Shell
function Lnk($path, $target) { if (-not $target -or -not (Test-Path $target)) { Write-Host "missing $target"; $target = "$env:WINDIR\System32\notepad.exe" }; $s = $ws.CreateShortcut($path); $s.TargetPath = $target; $s.Save() }
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -property productPath
Write-Host "vs: $vs"
Lnk 'C:\Demo\Tools\Visual Studio.lnk' $vs
Lnk 'C:\Demo\Tools\PowerShell.lnk' "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
Lnk 'C:\Demo\Tools\Command Prompt.lnk' "$env:WINDIR\System32\cmd.exe"
Lnk 'C:\Demo\Tools\Edge.lnk' 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
Lnk 'C:\Demo\Tools\Chrome.lnk' 'C:\Program Files\Google\Chrome\Application\chrome.exe'
Lnk 'C:\Demo\Tools\Firefox.lnk' 'C:\Program Files\Mozilla Firefox\firefox.exe'
Lnk 'C:\Demo\Games\Chess.lnk' "$env:WINDIR\System32\mmc.exe"
Lnk 'C:\Demo\Games\Solitaire.lnk' "$env:WINDIR\System32\charmap.exe"
Lnk 'C:\Demo\Games\Puzzle.lnk' "$env:WINDIR\System32\magnify.exe"
$root = Join-Path $env:LOCALAPPDATA 'DesktopOrganizer\State'
New-Item -ItemType Directory -Force $root | Out-Null
Copy-Item "$PSScriptRoot\state.json" (Join-Path $root 'application-state.json')
# A clean desktop: no icons of the build machine.
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name HideIcons -Value 1
Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue; Start-Sleep 3
if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer; Start-Sleep 5 }
# Wallpaper: a dark blue-violet gradient.
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 1024, 768
$g = [System.Drawing.Graphics]::FromImage($bmp)
$br = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.Point]::new(0,0)), ([System.Drawing.Point]::new(1024,768)), ([System.Drawing.Color]::FromArgb(10,18,40)), ([System.Drawing.Color]::FromArgb(20,36,80))
$g.FillRectangle($br, 0, 0, 1024, 768)
$path = New-Object System.Drawing.Drawing2D.GraphicsPath; $path.AddEllipse(-200, 380, 760, 560)
$pb = New-Object System.Drawing.Drawing2D.PathGradientBrush $path; $pb.CenterColor = [System.Drawing.Color]::FromArgb(150,110,60,200); $pb.SurroundColors = @([System.Drawing.Color]::FromArgb(0,110,60,200))
$g.FillPath($pb, $path); $g.Dispose()
$wp = 'C:\Demo\wallpaper.bmp'; $bmp.Save($wp, [System.Drawing.Imaging.ImageFormat]::Bmp)
Add-Type -Name P -Namespace N -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int SystemParametersInfo(int a, int b, string c, int d);'
[N.P]::SystemParametersInfo(20, 0, $wp, 3) | Out-Null
