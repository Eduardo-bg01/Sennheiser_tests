@echo off
:: Calibracion de la estacion con la Golden Unit (CHECK 1-4), sin probar unidades.
:: run.bat ya la pide sola al inicio de cada turno; use este archivo para repetirla
:: a pedido: despues de cambiar la Golden Unit o el E.A.R.S., o para verificar la estacion.
setlocal
set "ROOT=%~dp0"
pushd "%ROOT%"
set "RC=1"

if not exist "%ROOT%LevelTest.exe" (
    echo Falta LevelTest.exe: ejecute build-all.bat.
    goto :end
)

set "CALIBRATION=1"
start /wait "" "%ROOT%LevelTest.exe"
set "CALIBRATION="

echo.
python "%ROOT%scripts\calibracion_turno.py" --estado
set "RC=%errorlevel%"
if not "%RC%"=="0" (
    echo ************************************************************
    echo  ESTACION NO LIBERADA para este turno.
    echo  Repita la calibracion; si vuelve a fallar avise al responsable tecnico.
    echo ************************************************************
)

:end
pause
popd
exit /b %RC%
