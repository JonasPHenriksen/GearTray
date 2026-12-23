@echo off
REM Updates the installed GearTray: what the Update button on its General tab
REM opens, and a double-click does the same. The work is done by build.ps1
REM (build.bat -Update), in this order, and it stops at the first thing wrong:
REM
REM   1. every source file is compared with the version on GitHub
REM   2. a newer .NET 10 from Microsoft is fetched into .dotnet\ and checked
REM      against Microsoft's SHA-512
REM   3. GearTray is built with it and runs its own offline checks
REM   4. Microsoft Defender scans the new GearTray.exe
REM   5. one admin prompt, and it is installed; if the new one doesn't come up,
REM      the one from before is put back
REM
REM GearTray.exe carries .NET inside it, so Windows Update doesn't patch that
REM .NET: only this does.
setlocal
title Updating GearTray
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" -Update %*
endlocal & exit /b %ERRORLEVEL%
