@echo off
setlocal
set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=C:\Program Files\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
  echo Inno Setup 6 was not found at "%ISCC%".
  echo Install it with: winget install --id JRSoftware.InnoSetup --exact
  exit /b 1
)
"%ISCC%" "%~dp0ZBack.iss"
