@echo off
setlocal
set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "APP_EXE=%~dp0src\IdmClone.App\bin\Debug\net8.0-windows\IdmClone.App.exe"
if not exist "%APP_EXE%" (
    echo Building IDM Clone...
    "%DOTNET_ROOT%\dotnet.exe" build "%~dp0IdmClone.sln"
    if errorlevel 1 exit /b 1
)
start "" "%APP_EXE%" %*
