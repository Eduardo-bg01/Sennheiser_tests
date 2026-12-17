@echo off
setlocal

REM Builds every app into bin\ as one self-contained .exe each, plus the runtime
REM files run.bat needs. Run from anywhere; asks nothing.
REM Sound and image files are published next to each .exe (bin\audio, bin\PistaAudio,
REM bin\karmaPolice.wav), so the apps find them through their own folder.

set "ROOT=%~dp0..\"
set "BIN_DIR=%ROOT%bin"
REM build-all.bat oba: the same programs, same names, into bin-oba\ for the OBA
REM station. estacion_oba.txt makes its run.bat run every test on every model
REM (microphone and levels included), with no shift calibration and no upload to
REM Plus: each result is kept in resultados_oba\.
set "OBA="
if /i "%~1"=="oba" (
    set "OBA=1"
    set "BIN_DIR=%ROOT%bin-oba"
)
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
if not defined OBA copy /Y "%~dp0calibracionGolden.bat" "%BIN_DIR%\" >nul
REM A normal build must never keep the OBA marker: that station would skip calibration.
if defined OBA (
    > "%BIN_DIR%\estacion_oba.txt" echo Estacion OBA - run.bat corre todas las pruebas, sin calibracion de turno y sin enviar a Plus. Lo crea build-all.bat oba.
) else (
    del /q "%BIN_DIR%\estacion_oba.txt" >nul 2>&1
)
REM OBA conecta el Bluetooth a mano: no lleva show_bluetooth.ps1.
if defined OBA (
    del /q "%BIN_DIR%\show_bluetooth.ps1" >nul 2>&1
) else (
    copy /Y "%ROOT%show_bluetooth.ps1" "%BIN_DIR%\" >nul
)
REM Scripts without the developer tests. config.json is the station's own file
REM (not in git): copied when the repo has one, otherwise started from the example once.
robocopy "%ROOT%scripts" "%BIN_DIR%\scripts" /E /XF test_*.py config.example.json /XD __pycache__ /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 goto :fail
if not exist "%BIN_DIR%\scripts\config.json" copy /Y "%ROOT%scripts\config.example.json" "%BIN_DIR%\scripts\config.json" >nul

echo.
echo Packaging complete. Executables: %BIN_DIR%
echo Run tests with: %BIN_DIR%\run.bat
if defined OBA echo OBA station: every test on every model, no shift calibration, no upload to Plus.
if not defined OBA echo Golden Unit calibration on demand: %BIN_DIR%\calibracionGolden.bat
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
