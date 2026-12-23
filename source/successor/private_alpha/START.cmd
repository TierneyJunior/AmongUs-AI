@echo off
setlocal
title EHR AI Private Classic
py -3.13 -I -S -B "%~dp0start_private.py"
if errorlevel 1 (
  echo.
  echo The private session needs attention. Read the message above.
  pause
  exit /b 1
)
exit /b 0
