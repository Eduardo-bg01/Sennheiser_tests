@echo off
setlocal EnableDelayedExpansion
set "ROOT=%~dp0"
pushd "%ROOT%"

:: Estacion OBA: build-all.bat oba deja estacion_oba.txt junto a run.bat.
:: Corre todas las pruebas en todos los modelos (microfono y niveles incluidos),
:: sin calibracion de turno y sin enviar a Plus.
set "ESTACION_OBA="
if exist "%ROOT%estacion_oba.txt" (
    set "ESTACION_OBA=1"
    set "RUN_MICROPHONE=1"
)

set "APP_DIR=%ROOT%"
set "REFURBISH_TOOL=%ROOT%RefurbishToolArvato\RefurbishTool.exe"
if not exist "%REFURBISH_TOOL%" set "REFURBISH_TOOL=%ROOT%bin\RefurbishToolArvato\RefurbishTool.exe"

if not defined MAX_RETRIES set MAX_RETRIES=5
if not defined RETRY_DELAY set RETRY_DELAY=2

if not defined RUN_MICROPHONE set RUN_MICROPHONE=0
if /i "%RUN_MICROPHONE%"=="1" (set "QUICK_AUDIO=0") else (if not defined QUICK_AUDIO set QUICK_AUDIO=1)

:: Clean up previous test files and processes
echo Limpiando archivos y procesos previos...
for %%p in (AskForSerial2.exe AudioTest.exe BluetoothHeadphoneTest.exe MicroTestCloud.exe LevelTest.exe RefurbishTool.exe) do (
    taskkill /f /im %%p >nul 2>&1
)
del /q Prueba_* results.json MicroTest_* test_results* hearingPass* recorded* final_results* tiempo* diferen* resultado.png >nul 2>&1
if not defined SKIP_SERIAL_PROMPT del /q serial* >nul 2>&1

if not defined ESTACION_OBA if exist pendientes\*.xml (
    echo Reintentando resultados que no se subieron antes...
    python "%ROOT%scripts\converter.py" --retry-pending
)
if not defined ESTACION_OBA if exist pendientes\rechazados\*.xml (
    echo ************************************************************
    echo  AVISO: hay resultados RECHAZADOS por el servidor en
    echo  pendientes\rechazados. No se reintentan solos.
    echo  Avise al supervisor.
    echo ************************************************************
)

:: Verify all required executables exist
set "NEEDED=AskForSerial2.exe BluetoothHeadphoneTest.exe AudioTest.exe VolumeHelper.exe LevelTest.exe"
if /i "%RUN_MICROPHONE%"=="1" set "NEEDED=!NEEDED! MicroTestCloud.exe"
for %%f in (!NEEDED!) do (
    if not exist "%APP_DIR%%%f" (
        echo Error: %%f no encontrado. Ejecuta build-all.bat primero.
        set "ABORT_CODE=1"
        goto ABORT
    )
)

if defined ESTACION_OBA (
    echo Estacion OBA: sin RefurbishTool.
) else if not exist "%REFURBISH_TOOL%" (
    echo Aviso: RefurbishTool.exe no encontrado, se omite.
) else (
    echo.
    echo Abriendo RefurbishTool...
    start /wait "" "%REFURBISH_TOOL%"
    echo.
)

:: Station release per shift (customer Tooling Calibration): CHECK 1-4 with the
:: Golden Unit. calibracion_turno.py owns the limits and the record; exit 0 only
:: when the current shift has a PASS for this station, E.A.R.S. and Golden Unit.
:: OBA does not release per shift: it skips straight to the tests.
if defined ESTACION_OBA (
    echo Estacion OBA: todas las pruebas, sin calibracion de turno.
    goto AFTER_CALIBRATION
)
python "%ROOT%scripts\calibracion_turno.py" --estado
if errorlevel 1 (
    echo Calibracion de turno requerida - CHECK 1 a 4 con la Golden Unit...
    set "CALIBRATION=1"
    start /wait "" "%APP_DIR%LevelTest.exe"
    set "CALIBRATION="
    del /q results.json recorded* resultado.png >nul 2>&1
    python "%ROOT%scripts\calibracion_turno.py" --estado
    if errorlevel 1 (
        echo Error: la estacion NO esta liberada para este turno.
        echo Repita la calibracion; si vuelve a fallar avise al responsable tecnico.
        set "ABORT_CODE=8"
        goto ABORT
    )
)
:AFTER_CALIBRATION
echo.

echo.
:: Corporate GPO can block unsigned scripts; clear the "downloaded from internet" mark once.
:: OBA conecta y desconecta el Bluetooth a mano: no usa show_bluetooth.ps1.
if not defined ESTACION_OBA (
    powershell -NoProfile -Command "Unblock-File -LiteralPath '%ROOT%show_bluetooth.ps1' -ErrorAction SilentlyContinue"
    powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%show_bluetooth.ps1" -Mode connect
)
echo.

:: Record start time
for /f %%i in ('powershell -command "[int64](Get-Date).ToUniversalTime().Subtract([datetime]\"1970-01-01\").TotalMilliseconds"') do set timestamp=%%i
echo %timestamp% > tiempo1.txt


:GET_SERIAL
if defined SKIP_SERIAL_PROMPT (
    if not exist serial.txt (
        echo Error: serial.txt requerido con SKIP_SERIAL_PROMPT activo.
        set "ABORT_CODE=1"
        goto ABORT
    )
) else (
    start /wait "" "%APP_DIR%AskForSerial2.exe"
    if not exist serial.txt (
        echo Error: AskForSerial2 no genero serial.txt.
        set "ABORT_CODE=1"
        goto ABORT
    )
)

:SET_VOLUME_50
echo Configurando volumen a 85%% antes de la prueba de controles...
"%APP_DIR%VolumeHelper.exe" 85 >nul 2>&1 || echo No se pudo configurar volumen.

:TEST_CONTROLS
set /a CONTROLS_ATTEMPTS=0
:RETRY_CONTROLS
set /a CONTROLS_ATTEMPTS+=1
start /wait "" "%APP_DIR%BluetoothHeadphoneTest.exe"
call :wait_for_result_file "Prueba_*.txt" 5
if exist Prueba_*.txt (
    echo [CONTROLS] Reporte de botones registrado
    for /f "usebackq delims=" %%a in (`powershell -NoProfile -Command "$line = (Select-String -Path Prueba_*.txt -Pattern 'Dispositivo' | Select-Object -First 1).Line; $line.Substring($line.IndexOf(':') + 1).Trim()"`) do set "DEVICE_NAME=%%a"
    for /f "usebackq delims=" %%a in (`powershell -NoProfile -Command "$line = (Select-String -Path Prueba_*.txt -Pattern '^MAC' | Select-Object -First 1).Line; $line.Substring($line.IndexOf(':') + 1).Trim()"`) do set "DEVICE_MAC=%%a"
    call :detect_level_test
    call :set_audio_volume
    goto TEST_AUDIO
)
if !CONTROLS_ATTEMPTS! LSS %MAX_RETRIES% (
    echo [CONTROLS] Sin reporte - Intento !CONTROLS_ATTEMPTS!/%MAX_RETRIES%
    goto RETRY_CONTROLS
)
echo [CONTROLS] FAILED - Max retries exceeded
set "ABORT_CODE=3"
goto ABORT

:TEST_AUDIO
set /a AUDIO_ATTEMPTS=0
:RETRY_AUDIO
set /a AUDIO_ATTEMPTS+=1
start /wait "" "%APP_DIR%AudioTest.exe"
timeout /t %RETRY_DELAY% /nobreak >nul
if exist hearingPassResults.txt (
    findstr /x /c:"True" hearingPassResults.txt >nul 2>&1
    if !errorlevel! EQU 0 (
        echo [AUDIO] PASSED
        goto POST_AUDIO
    )
    rem El operador rechazo la unidad: se registra el fallo y se continua,
    rem el veredicto sobrevive en hearingPassResults.txt para getFinalResults.py.
    echo [AUDIO] FAILED por operador - se registra el fallo y se continua.
    goto POST_AUDIO
)
if !AUDIO_ATTEMPTS! LSS %MAX_RETRIES% (
    echo [AUDIO] Sin resultado - Intento !AUDIO_ATTEMPTS!/%MAX_RETRIES%
    goto RETRY_AUDIO
)
echo [AUDIO] FAILED - Max retries exceeded
set "ABORT_CODE=2"
goto ABORT

:POST_AUDIO
if /i "%RUN_MICROPHONE%"=="1" (
    echo Configurando volumen a 85%% antes de la prueba de microfono...
    "%APP_DIR%VolumeHelper.exe" 85 >nul 2>&1 || echo No se pudo configurar volumen.
    goto TEST_MICROPHONE
)
goto SETUP_VOLUME

:TEST_MICROPHONE
set /a MIC_ATTEMPTS=0
:RETRY_MICROPHONE
set /a MIC_ATTEMPTS+=1
start /wait "" "%APP_DIR%MicroTestCloud.exe"
call :wait_for_result_file "MicroTest_*.txt" 5
if exist MicroTest_*.txt (
    echo [MICROPHONE] Reporte de microfono registrado
    goto SETUP_VOLUME
)
if !MIC_ATTEMPTS! LSS %MAX_RETRIES% (
    echo [MICROPHONE] Sin reporte - Intento !MIC_ATTEMPTS!/%MAX_RETRIES%
    goto RETRY_MICROPHONE
)
echo [MICROPHONE] FAILED - Max retries exceeded
set "ABORT_CODE=4"
goto ABORT

:SETUP_VOLUME
if /i "%RUN_LEVEL%"=="0" (
    echo [LEVELS] Omitido - el modelo "!DEVICE_NAME!" no es familia HD/IE.
    goto GENERATE_RESULTS
)
rem LevelTest aplica LEVEL_VOLUME a la salida que elige el operador
rem y lo baja solo si la senal satura el E.A.R.S.
set "LEVEL_VOLUME=85"
echo Volumen de la prueba de nivel: !LEVEL_VOLUME!%%

:TEST_LEVELS
set /a LEVELS_ATTEMPTS=0
:RETRY_LEVELS
set /a LEVELS_ATTEMPTS+=1
start /wait "" "%APP_DIR%LevelTest.exe"
timeout /t %RETRY_DELAY% /nobreak >nul
if exist results.json (
    echo [LEVELS] Medicion registrada
    goto GENERATE_RESULTS
)
if !LEVELS_ATTEMPTS! LSS %MAX_RETRIES% (
    echo [LEVELS] Sin medicion - Intento !LEVELS_ATTEMPTS!/%MAX_RETRIES%
    goto RETRY_LEVELS
)
echo [LEVELS] FAILED - Max retries exceeded
set "ABORT_CODE=5"
goto ABORT

:GENERATE_RESULTS
for /f %%i in ('powershell -command "[int64](Get-Date).ToUniversalTime().Subtract([datetime]\"1970-01-01\").TotalMilliseconds"') do set timestamp=%%i
echo %timestamp% > tiempo2.txt

set "RESULT_ARGS=--some"
if "%RUN_LEVEL%"=="1" set "RESULT_ARGS=!RESULT_ARGS! --require-levels"
if /i "%RUN_MICROPHONE%"=="1" set "RESULT_ARGS=!RESULT_ARGS! --require-mic"
python "%ROOT%scripts\getFinalResults.py" !RESULT_ARGS!
if errorlevel 1 (
    echo.
    echo ************************************************************
    echo  ERROR: no se pudieron generar los resultados de esta unidad.
    echo  La unidad NO fue registrada. Avise al supervisor.
    echo ************************************************************
    pause
    popd
    exit /b 6
)

for /f "delims=" %%i in ('powershell -command "$t1 = Get-Content tiempo1.txt; $t2 = Get-Content tiempo2.txt; [math]::Round(($t2 - $t1)/60000,2)"') do set diff_min=%%i
echo %diff_min% > diferencia_minutos.txt

set "UPLOAD_FAILED="
:: OBA no envia a Plus: el resultado de cada unidad queda en resultados_oba\.
if defined ESTACION_OBA (
    call :save_oba_result
    goto CLEANUP_BLUETOOTH
)

:: converter.py: 0 sent, 1 kept to retry, 2 rejected, 3 no connection to Plus (kept).
python "%ROOT%scripts\converter.py"
set "UPLOAD_RC=%errorlevel%"
if "%UPLOAD_RC%"=="1" set "UPLOAD_FAILED=1"
if "%UPLOAD_RC%"=="2" set "UPLOAD_FAILED=2"
if "%UPLOAD_RC%"=="3" (
    echo.
    echo Sin conexion a Plus: el resultado quedo en "pendientes" y se envia
    echo cuando se configure el endpoint de Plus en scripts\config.json.
)
if not "%UPLOAD_RC%"=="0" if not "%UPLOAD_RC%"=="3" if not defined UPLOAD_FAILED set "UPLOAD_FAILED=1"

:CLEANUP_BLUETOOTH
echo Limpiando dispositivos Bluetooth...
powershell -NoProfile -Command "$mac = ($env:DEVICE_MAC -replace '[^0-9A-Fa-f]',''); if ($mac.Length -eq 12) { $ErrorActionPreference = 'SilentlyContinue'; Get-PnpDevice -Class Bluetooth | Where-Object { $_.InstanceId -match $mac } | Remove-PnpDevice -Confirm:$false }" >nul 2>&1

if not defined ESTACION_OBA powershell -NoProfile -ExecutionPolicy Bypass -File "%ROOT%show_bluetooth.ps1" -Mode disconnect

if "%UPLOAD_FAILED%"=="2" (
    echo.
    echo ************************************************************
    echo  ATENCION: el servidor RECHAZO el resultado de esta unidad.
    echo  Quedo en pendientes\rechazados y NO se reintenta solo.
    echo  Avise al supervisor.
    echo ************************************************************
    pause
    popd
    exit /b 9
)
if defined UPLOAD_FAILED (
    echo.
    echo ************************************************************
    echo  ATENCION: el resultado NO se subio a la nube.
    echo  Quedo guardado en la carpeta "pendientes" y se reintentara
    echo  automaticamente al iniciar la siguiente prueba.
    echo ************************************************************
    pause
    popd
    exit /b 7
)

echo.
echo Pruebas completadas. Tiempo total: %diff_min% min
echo.
popd
exit /b 0

:ABORT
echo.
echo ************************************************************
echo  PRUEBA DETENIDA. La unidad NO fue registrada.
echo  Revise el mensaje de arriba y el equipo de prueba,
echo  y repita la prueba completa de esta unidad.
echo ************************************************************
pause
popd
exit /b %ABORT_CODE%

:set_audio_volume
set "MODEL_IS_RS=NO"
for /f %%r in ('powershell -NoProfile -Command "if ((($env:DEVICE_NAME) -replace '[^A-Za-z0-9]','').ToUpper().StartsWith('RS')) { 'YES' } else { 'NO' }"') do set "MODEL_IS_RS=%%r"
if /i "!MODEL_IS_RS!"=="YES" (set "VOLUME_PCT=95") else (set "VOLUME_PCT=85")
rem AudioTest aplica AUDIO_VOLUME a la salida que elige el operador.
set "AUDIO_VOLUME=!VOLUME_PCT!"
echo Volumen de la prueba de audio: !VOLUME_PCT!%%
exit /b 0

:detect_level_test
REM Solo las familias HD e IE se miden en LevelTest. HDR y RS (inalambricos /
REM de TV con base) quedan fuera a proposito: no hay jack que medir, y
REM getFinalResults.py deja sus campos de nivel como N/A.
REM NO "arreglar" este regex para incluirlos sin revisar antes LevelTest.
set "RUN_LEVEL=0"
set "LEVEL_MATCH=NO"
for /f %%r in ('powershell -NoProfile -Command "if ((($env:DEVICE_NAME) -replace '[^A-Za-z0-9]','').ToUpper() -match '(HD|IE)[0-9]') { 'YES' } else { 'NO' }"') do set "LEVEL_MATCH=%%r"
if /i "!LEVEL_MATCH!"=="YES" set "RUN_LEVEL=1"
REM OBA mide todos los modelos: el operador conecta el cable al E.A.R.S.
if defined ESTACION_OBA set "RUN_LEVEL=1"
echo Modelo detectado: !DEVICE_NAME!  ^(LevelTest: !RUN_LEVEL!, MicroTest: %RUN_MICROPHONE%^)
exit /b 0

:save_oba_result
REM final_results.json se borra al iniciar la siguiente unidad: se guarda una copia.
set "OBA_SERIAL="
set /p OBA_SERIAL=<serial.txt
if not exist resultados_oba mkdir resultados_oba
set "OBA_FILE=resultados_oba\!OBA_SERIAL!_%timestamp%.json"
copy /Y final_results.json "!OBA_FILE!" >nul
if errorlevel 1 (
    echo AVISO: no se pudo guardar el resultado en resultados_oba. Avise al supervisor.
    pause
    exit /b 1
)
echo Resultado guardado en !OBA_FILE! - no se envia a Plus.
exit /b 0

:wait_for_result_file
set "LOCAL_PATTERN=%~1"
set /a MAX_WAIT=%~2
set /a ELAPSED=0

:wait_for_result_file_loop
if exist "%LOCAL_PATTERN%" exit /b 0
if !ELAPSED! GEQ !MAX_WAIT! exit /b 1
timeout /t 1 /nobreak >nul
set /a ELAPSED+=1
goto wait_for_result_file_loop
