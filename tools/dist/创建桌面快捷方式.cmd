@echo off
rem ASCII-only on purpose: a batch file with UTF-8 Chinese text is parsed with
rem the console's ANSI code page and breaks apart. The Chinese shortcut name is
rem built from its code points inside PowerShell instead.
setlocal
set "TARGET=%~dp0app\Yomi.exe"
set "WORKDIR=%~dp0app"
rem Absolute path first: a stripped-down PATH should not break the launcher.
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=powershell"

if not exist "%TARGET%" (
  echo app\Yomi.exe not found.
  echo Please extract the whole zip into a folder first, then run this file.
  pause
  exit /b 1
)

"%PS%" -NoProfile -ExecutionPolicy Bypass -Command "$d=[Environment]::GetFolderPath('Desktop'); $n='Yomi '+[char]0x5F55+[char]0x5C4F+'.lnk'; $l=Join-Path $d $n; $s=(New-Object -ComObject WScript.Shell).CreateShortcut($l); $s.TargetPath=$env:TARGET; $s.WorkingDirectory=$env:WORKDIR; $s.IconLocation=$env:TARGET+',0'; $s.Save()"

if errorlevel 1 (
  echo Could not create the shortcut. You can drag app\Yomi.exe to the Desktop instead.
  pause
  exit /b 1
)

echo Shortcut created on your Desktop.
pause
