@echo off
setlocal
cd /d "%~dp0"
echo =============================================
echo PadBridge - BUILD
echo =============================================
where dotnet >nul 2>nul
if errorlevel 1 (
  echo .NET 8 SDK not found. https://dotnet.microsoft.com/download/dotnet/8.0
  goto :fail
)
dotnet restore
if errorlevel 1 goto :fail
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
if errorlevel 1 goto :fail
echo.
echo BUILD SUCCEEDED.
echo EXE: publish\PadBridge.exe
pause
exit /b 0
:fail
echo.
echo BUILD FAILED.
pause
exit /b 1
