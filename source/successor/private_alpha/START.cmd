@echo off
setlocal
title EHR AI - Windows setup
cd /d "%SystemRoot%\System32"
set "PATH=%ProgramFiles%\dotnet;%SystemRoot%;%LocalAppData%\Programs\Python\Launcher;%LocalAppData%\Microsoft\WindowsApps;%PATH%"
call :python
if errorlevel 1 (
  echo Python 3.13 x64 with Tk is required. Windows Package Manager will open its installer.
  call :install Python.Python.3.13
  if errorlevel 1 goto help
  call :python
  if errorlevel 1 goto help
)
call :runtime
if errorlevel 1 (
  echo The Microsoft .NET 8 runtime is required. Windows Package Manager will open its installer.
  call :install Microsoft.DotNet.Runtime.8
  if errorlevel 1 goto help
  call :runtime
  if errorlevel 1 goto help
)
"%PYBIN%" %PYOPT% -I -S -B "%~dp0start_private.py"
if errorlevel 1 (
  echo Check the message above before trying again.
  pause
  exit /b 1
)
exit /b 0
:python
set "PYBIN=py.exe"
set "PYOPT=-3.13"
py.exe -3.13 -I -S -B -c "import sys, tkinter;sys.exit(sys.maxsize < 2**32)" >nul 2>&1
if not errorlevel 1 exit /b 0
set "PYBIN=%LocalAppData%\Programs\Python\Python313\python.exe"
set "PYOPT="
if not exist "%PYBIN%" exit /b 1
"%PYBIN%" -I -S -B -c "import sys, tkinter;sys.exit(sys.maxsize < 2**32 or sys.version_info[:2] != (3,13))"
exit /b %errorlevel%
:runtime
dotnet.exe --list-runtimes 2>nul | findstr.exe /b /l /c:"Microsoft.NETCore.App 8.0." >nul
exit /b %errorlevel%
:install
winget.exe install --source winget --id %1 --exact --architecture x64 --interactive
exit /b %errorlevel%
:help
echo Setup stopped. Check Windows App Installer, Python 3.13 x64 with Tk and .NET 8 x64.
echo Read START HERE.html for the manual setup. Then open START.cmd again.
pause
exit /b 1
