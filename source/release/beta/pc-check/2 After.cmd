@echo off
setlocal
py -3.13 -I -S -B "%~dp0check_pc.py" after
set "status=%errorlevel%"
pause
exit /b %status%
