@echo off
setlocal EnableExtensions DisableDelayedExpansion
title CfxSetup check
cd /d "%~dp0"
set "OUT=%~dp0check_result.txt"
echo CfxSetup check > "%OUT%" 2>nul
if not exist "%OUT%" set "OUT=%TEMP%\check_result.txt"
echo Checking, please wait about 15 seconds...

echo CfxSetup check  %DATE% %TIME% > "%OUT%"
call :Title "1. Windows"
ver >> "%OUT%"
echo %PROCESSOR_ARCHITECTURE% >> "%OUT%"
reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v ProductName >> "%OUT%" 2>&1
reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v CurrentBuild >> "%OUT%" 2>&1

call :Title "2. .NET Framework (Release must be 393295 = 0x6004f or more)"
reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Release >> "%OUT%" 2>&1
reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Version >> "%OUT%" 2>&1

call :Title "3. Files (Zone.Identifier = blocked by Windows)"
dir /r "%~dp0." >> "%OUT%" 2>&1
dir "%~dp0lang" >> "%OUT%" 2>&1

call :Title "4. Start CfxSetup.exe"
net session >nul 2>&1
if errorlevel 1 (echo Administrator: no>> "%OUT%") else (echo Administrator: yes>> "%OUT%")
if not exist "%~dp0CfxSetup.exe" echo CfxSetup.exe is NOT in this folder >> "%OUT%"
if not exist "%~dp0CfxSetup.exe" goto Events
:: No redirection here: the started program would inherit and lock the result file
start "" "%~dp0CfxSetup.exe"
echo start result: %errorlevel% >> "%OUT%"
ping -n 9 127.0.0.1 >nul
tasklist /FI "IMAGENAME eq CfxSetup.exe" >> "%OUT%" 2>&1

:Events
call :Title "5. startup_error.txt"
if exist "%~dp0startup_error.txt" type "%~dp0startup_error.txt" >> "%OUT%"
if exist "%TEMP%\startup_error.txt" type "%TEMP%\startup_error.txt" >> "%OUT%"
call :Title "6. Program errors in the last hour"
wevtutil qe Application /q:"*[System[Provider[@Name='.NET Runtime' or @Name='Application Error'] and TimeCreated[timediff(@SystemTime) <= 3600000]]]" /c:6 /rd:true /f:text >> "%OUT%" 2>&1
call :Title "7. Blocked by company policy or antivirus"
wevtutil qe "Microsoft-Windows-AppLocker/EXE and DLL" /q:"*[System[TimeCreated[timediff(@SystemTime) <= 3600000]]]" /c:5 /rd:true /f:text >> "%OUT%" 2>&1
wevtutil qe "Microsoft-Windows-CodeIntegrity/Operational" /q:"*[System[TimeCreated[timediff(@SystemTime) <= 3600000]]]" /c:5 /rd:true /f:text >> "%OUT%" 2>&1
wevtutil qe "Microsoft-Windows-Windows Defender/Operational" /q:"*[System[(EventID=1116 or EventID=1117 or EventID=1121)]]" /c:5 /rd:true /f:text >> "%OUT%" 2>&1

echo.
echo Done. Send this file to T1B:
echo "%OUT%"
echo.
pause
exit /b 0

:Title
echo.>> "%OUT%"
echo ==== %~1 ====>> "%OUT%"
exit /b 0
