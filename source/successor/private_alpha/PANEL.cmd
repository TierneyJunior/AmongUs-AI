@echo off
setlocal
title EHR AI Optional Desktop Panel
echo Desktop mode uses a separate controller. For Edit and Settings, use PLAY.cmd.
py -3.13 -I -S -B "%~dp0start_private.py" --play --panel --confirm-private-local
if errorlevel 1 (
  echo Check the message above. Use START.cmd for first setup or recovery.
  pause
  exit /b 1
)
exit /b 0
