@echo off
REM Builds GearTray as one small exe in publish\GearTray.exe (the exe itself
REM needs only the .NET 10 Desktop Runtime).
REM
REM The .NET 10 SDK is kept inside this project, the same way as git: .dotnet\
REM is the official SDK zip (dotnet-sdk-10.0.x-win-x64.zip) unpacked, and
REM NuGet's packages and caches go to .nuget\. Both are gitignored, nothing is
REM installed machine-wide, and nuget.config is the only NuGet config read.
REM Without .dotnet\, a dotnet SDK on PATH builds it instead.
REM
REM To install or update the copy Windows starts at sign-in, exit the running
REM GearTray first (tray icon > Exit), then run, as administrator:
REM
REM     publish\GearTray.exe --install-startup
REM
REM which copies it to C:\Program Files\GearTray and (re)creates the logon task.
setlocal
REM No labels: cmd can miss them in a file with LF line endings, as this one
REM is stored. The quotes keep a ")" in PATH, as in "(x86)", from ending the block.
set "DOTNET=dotnet"
if exist "%~dp0.dotnet\dotnet.exe" (
    set "DOTNET=%~dp0.dotnet\dotnet.exe"
    set "DOTNET_ROOT=%~dp0.dotnet"
    set "DOTNET_CLI_HOME=%~dp0.dotnet\home"
    set "PATH=%~dp0.dotnet;%PATH%"
)
set "NUGET_PACKAGES=%~dp0.nuget\packages"
set "NUGET_HTTP_CACHE_PATH=%~dp0.nuget\http-cache"
set "NUGET_PLUGINS_CACHE_PATH=%~dp0.nuget\plugins-cache"
set "NUGET_SCRATCH=%~dp0.nuget\scratch"
REM NuGet writes a default NuGet.Config to %APPDATA%\NuGet whatever config it
REM is given; for this build %APPDATA% points into .nuget\ instead. The one
REM thing it still writes outside this folder is an empty marker file,
REM %LOCALAPPDATA%\NuGet\Migrations\1, a folder it asks Windows for directly.
set "APPDATA=%~dp0.nuget\appdata"
set "DOTNET_NOLOGO=1"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_GENERATE_ASPNET_CERTIFICATE=false"
set "DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false"
"%DOTNET%" publish "%~dp0GearTray\GearTray.csproj" -c Release -r win-x64 --self-contained false ^
    -p:PublishSingleFile=true -p:DebugType=none -o "%~dp0publish" -nologo ^
    --disable-build-servers -p:RestoreConfigFile="%~dp0nuget.config"
endlocal & exit /b %ERRORLEVEL%
