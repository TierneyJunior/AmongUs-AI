@echo off
setlocal
if not exist "%LOCALAPPDATA%\EHR-AI\Beta-20261201\Game\Among Us.exe" (
  call "%~dp0START.cmd"
  exit /b
)
where pyw >nul 2>&1
if errorlevel 1 (
  echo Install Python 3.13 x64 with the Windows launcher or use START.cmd.
  pause
  exit /b 1
)
start "" /b pyw -3.13 -I -S -B "%~dp0start_private.py" --play --ingame --confirm-private-local
exit /b 0
