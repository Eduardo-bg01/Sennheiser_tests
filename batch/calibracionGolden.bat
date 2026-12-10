@echo off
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
