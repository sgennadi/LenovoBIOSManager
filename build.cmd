@echo off
setlocal EnableExtensions
cd /d "%~dp0"
where dotnet >nul 2>&1 || (echo ERROR: Install .NET 10 SDK. & exit /b 1)
dotnet --list-sdks | findstr /b /c:"10." >nul || (echo ERROR: .NET 10 SDK not found. & exit /b 1)
dotnet run --project tests\Core.Tests\Core.Tests.csproj -c Release || exit /b 1
dotnet publish src\Gui\Gui.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o out\GUI || exit /b 1
dotnet publish src\Cli\Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o out\CLI || exit /b 1
if not exist out\GUI\LenovoBIOSManager.exe exit /b 1
if not exist out\CLI\LenovoBIOSManager.Cli.exe exit /b 1
rem The service-only command must refuse interactive execution before opening inventory or contacting AD.
out\CLI\LenovoBIOSManager.Cli.exe enterprise-inventory-service 11111111-1111-1111-1111-111111111111 auto 4 --silent > out\service-refusal-fixture.log
if not "%ERRORLEVEL%"=="2" exit /b 1
findstr /C:"This command must be launched by Windows Service Control Manager" out\service-refusal-fixture.log >nul || exit /b 1
del /q out\service-refusal-fixture.log
dotnet build src\WinPE\WinPE.csproj -c Release -o out\CLI\WinPE || exit /b 1
if not exist out\CLI\WinPE\LenovoBIOSManager.WinPE.exe exit /b 1
out\CLI\WinPE\LenovoBIOSManager.WinPE.exe --help || exit /b 1
out\CLI\WinPE\LenovoBIOSManager.WinPE.exe --self-test || exit /b 1
echo Build complete: out\GUI, out\CLI and out\CLI\WinPE
exit /b 0
