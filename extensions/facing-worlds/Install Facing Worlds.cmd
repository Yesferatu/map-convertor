@echo off
setlocal
title Facing Worlds - Baseline 5.8.1
echo Facing Worlds - Unity 2022 - Baseline 5.8.1
echo Keep this console open until the progress window finishes.
if not exist "%~dp0converter\start.py" goto extract
py -3 -I -c "import sys; assert sys.version_info >= (3,8)" >nul 2>&1
if not errorlevel 1 goto launcher
python -I -c "import sys; assert sys.version_info >= (3,8)" >nul 2>&1
if errorlevel 1 goto missing
python -I -B -u -X utf8 "%~dp0converter\start.py" %*
goto done
:launcher
py -3 -I -B -u -X utf8 "%~dp0converter\start.py" %*
:done
set "result=%ERRORLEVEL%"
if "%result%"=="0" exit /b 0
echo Installer stopped with code %result%. Check the message above.
pause
exit /b %result%
:extract
echo Choose Extract All on the ZIP. Keep the launcher beside the converter folder.
pause
exit /b 1
:missing
echo Python 3.8 or newer is required. Include Tcl/Tk for the progress window.
pause
exit /b 1
