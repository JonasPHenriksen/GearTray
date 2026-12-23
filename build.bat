@echo off
REM Builds GearTray as one exe with .NET included: publish\GearTray.exe runs on
REM any Windows 10/11 PC without installing anything else. The work is done by
REM build.ps1 next to this file, which asks before it downloads or installs:
REM
REM   - the .NET 10 SDK (the official zip from Microsoft), into .dotnet\
REM   - .NET's runtime packages from nuget.org, into .nuget\
REM   - optional, for the CPU temperature on AMD Ryzen: PawnIO's signed
REM     AMDFamily17.bin next to the exe, and the PawnIO driver, which its own
REM     installer puts in system-wide (C:\Program Files\PawnIO)
REM   - optional: installing GearTray (C:\Program Files\GearTray and a logon
REM     task that starts it with admin rights), or updating it
REM
REM .dotnet\ and .nuget\ are gitignored and nothing else is installed
REM machine-wide; nuget.config is the only NuGet config read. A .NET 10 SDK
REM already installed on the PC is used when .dotnet\ isn't there.
REM
REM   build.bat               asks each question
REM   build.bat -Yes          yes to everything (unattended)
REM   build.bat -NoOptional   yes to what the build needs, no to the rest
REM   build.bat -Check        also runs every offline check after the build
REM                           (combine: build.bat -NoOptional -Check)
REM
REM update.bat updates an installed GearTray, with a few checks more (it runs
REM build.bat -Update). Settings move between PCs as a file: GearTray's settings
REM window, General tab, Backup (Export settings / Import settings).
REM No labels: cmd can miss them in a file with LF line endings, as this one
REM is stored.
setlocal
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
endlocal & exit /b %ERRORLEVEL%
