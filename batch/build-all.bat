@echo off
setlocal

REM Builds every app into bin\ as one self-contained .exe each, plus the runtime
REM files run.bat needs. Run from anywhere; asks nothing.
REM Sound and image files are published next to each .exe (bin\audio, bin\PistaAudio,
REM bin\karmaPolice.wav), so the apps find them through their own folder.

set "ROOT=%~dp0..\"
set "BIN_DIR=%ROOT%bin"
set "PUBLISH_FLAGS=-c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false"

echo Checking for .NET SDK...
for /f "usebackq tokens=*" %%S in (`dotnet --list-sdks 2^>nul`) do goto :sdkfound
echo No .NET SDK is installed.
echo Install the .NET 9 SDK from: https://aka.ms/dotnet/download
exit /b 1

:sdkfound
if not exist "%BIN_DIR%" mkdir "%BIN_DIR%"

echo Building projects...
call :publish VolumeHelper            "%ROOT%tools\VolumeHelper\VolumeHelper.csproj" || goto :fail
call :publish BluetoothHeadphoneTest  "%ROOT%apps\FunctionalButtonTest\BluetoothHeadphoneTest.csproj" || goto :fail
call :publish MicroTestCloud          "%ROOT%apps\MicroTestCloud\MicroTestCloud\MicroTestCloud.csproj" || goto :fail
call :publish AskForSerial2           "%ROOT%apps\pruebasAudifonos\AskForSerial2\AskForSerial2\AskForSerial2.csproj" || goto :fail
call :publish AudioTest               "%ROOT%apps\pruebasAudifonos\AudioTest\AudioTest\AudioTest.csproj" || goto :fail
call :publish LevelTest               "%ROOT%apps\pruebasAudifonos\LevelTest\HeadPhoneTest2\HeadPhoneTest2.csproj" || goto :fail

echo.
echo Copying runtime files...
copy /Y "%~dp0run.bat" "%BIN_DIR%\" >nul
copy /Y "%~dp0calibracionGolden.bat" "%BIN_DIR%\" >nul
copy /Y "%ROOT%show_bluetooth.ps1" "%BIN_DIR%\" >nul
REM Scripts without the developer tests. config.json is the station's own file
REM (not in git): copied when the repo has one, otherwise started from the example once.
robocopy "%ROOT%scripts" "%BIN_DIR%\scripts" /E /XF test_*.py config.example.json /XD __pycache__ /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 goto :fail
if not exist "%BIN_DIR%\scripts\config.json" copy /Y "%ROOT%scripts\config.example.json" "%BIN_DIR%\scripts\config.json" >nul

echo.
echo Packaging complete. Executables: %BIN_DIR%
echo Run tests with: %BIN_DIR%\run.bat
echo Golden Unit calibration on demand: %BIN_DIR%\calibracionGolden.bat
exit /b 0

REM Publishes one project into a scratch folder and merges it into bin\.
:publish
echo Building %~1...
set "OUT=%BIN_DIR%\_publish_%~1"
dotnet publish "%~2" %PUBLISH_FLAGS% -o "%OUT%"
if errorlevel 1 exit /b 1
robocopy "%OUT%" "%BIN_DIR%" /E /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 exit /b 1
rmdir /s /q "%OUT%"
exit /b 0

:fail
echo Build failed!
exit /b 1
