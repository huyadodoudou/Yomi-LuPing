@echo off
rem ASCII-only on purpose: a batch file with UTF-8 Chinese text is parsed with
rem the console's ANSI code page and breaks apart.
setlocal
set "TARGET=%~dp0app\Yomi.exe"
rem Absolute path first: a stripped-down PATH should not break the launcher.
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=powershell"

if not exist "%TARGET%" (
  echo app\Yomi.exe not found.
  echo Please extract the whole zip into a folder first, then run this file.
  pause
  exit /b 1
)

rem First run: put a shortcut on the Desktop so later launches are one click.
"%PS%" -NoProfile -ExecutionPolicy Bypass -Command "$d=[Environment]::GetFolderPath('Desktop'); $n='Yomi '+[char]0x5F55+[char]0x5C4F+'.lnk'; $l=Join-Path $d $n; if (-not (Test-Path $l)) { $s=(New-Object -ComObject WScript.Shell).CreateShortcut($l); $s.TargetPath=$env:TARGET; $s.WorkingDirectory=(Split-Path $env:TARGET); $s.IconLocation=$env:TARGET+',0'; $s.Save() }" >nul 2>&1

start "" "%TARGET%"
