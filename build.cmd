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
echo Build complete: out\GUI and out\CLI
exit /b 0
