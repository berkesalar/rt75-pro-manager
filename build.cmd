@echo off
rem Builds RT75 Pro Manager from this source:  build.cmd         the app, into the folder "build"
rem                                            build.cmd test    the tests first (a few minutes), then the app
rem Needs Windows and the .NET 10 SDK, nothing else: https://dotnet.microsoft.com/download/dotnet/10.0
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul || (
  echo The .NET 10 SDK is needed: https://dotnet.microsoft.com/download/dotnet/10.0
  exit /b 1
)
if /i "%~1"=="test" (
  dotnet run --project app\Tests -c Release || exit /b 1
)
dotnet publish app\App\App.csproj -c Release -o build --nologo || exit /b 1
echo.
echo Done: build\RT75 Pro Manager.exe
echo It is portable: copy it into a folder of your own, for example in Documents, and start it there.
