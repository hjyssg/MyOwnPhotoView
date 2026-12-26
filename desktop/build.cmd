@echo off
setlocal
cd /d "%~dp0"
set "DOTNET_CLI_HOME=%CD%\.cli"
set "APPDATA=%DOTNET_CLI_HOME%"
set DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet restore --configfile NuGet.Config || exit /b 1
dotnet build -c Release --no-restore -o out -p:UseSharedCompilation=false
