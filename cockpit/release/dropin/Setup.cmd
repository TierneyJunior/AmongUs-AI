@echo off
setlocal
cd /d "%SystemRoot%\System32"
set "PATH=%ProgramFiles%\dotnet;%SystemRoot%\System32;%LocalAppData%\Microsoft\WindowsApps"
call :python
if errorlevel 1 (
  echo Python 3.13 x64 with Tk is required. Choose the default install folder.
  winget.exe install --source winget --id Python.Python.3.13 --exact --architecture x64 --interactive
  call :python
  if errorlevel 1 goto help
)
call :runtime
if errorlevel 1 (
  echo Microsoft .NET 8 x64 runtime is required.
  winget.exe install --source winget --id Microsoft.DotNet.Runtime.8 --exact --architecture x64 --interactive
  call :runtime
  if errorlevel 1 goto help
)
"%PYBIN%" -I -S -B -X utf8 "%~dp0attach.py" --check
if errorlevel 1 goto help
echo Ready. Open Among Us.exe and host Local Classic on The Skeld.
pause
exit /b 0
:python
set "PYBIN=%LocalAppData%\Programs\Python\Python313\python.exe"
if not exist "%PYBIN%" set "PYBIN=%ProgramFiles%\Python313\python.exe"
if not exist "%PYBIN%" exit /b 1
"%PYBIN%" -I -S -B -c "import sys,tkinter;sys.exit(sys.maxsize < 2**32 or sys.version_info[:2] != (3,13))"
exit /b %errorlevel%
:runtime
"%ProgramFiles%\dotnet\dotnet.exe" --list-runtimes 2>nul | findstr.exe /b /l /c:"Microsoft.NETCore.App 8.0." >nul
exit /b %errorlevel%
:help
echo Check EHR 8.1.2, PC build 7784, Python 3.13 x64 with Tk and .NET 8 x64.
echo Read EHR-AI\Read me.txt for details.
pause
exit /b 1
