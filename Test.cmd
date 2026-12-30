@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "bin\" mkdir "bin"
set "SOURCES=src\Bridge.cs src\Protocol.cs src\Resolver.cs src\Routes.cs src\Diagnostics.cs src\NetworkState.cs"
"%CSC%" /nologo /warnaserror /codepage:65001 /out:bin\Offline.exe %SOURCES% tests\Offline.cs
if errorlevel 1 goto failed
"bin\Offline.exe"
if errorlevel 1 goto failed
"%CSC%" /nologo /warnaserror /codepage:65001 /main:UULink.Ui /win32manifest:src\app.manifest /resource:docs\codex.txt,codex.txt /out:bin\Ui.exe %SOURCES% /reference:System.Runtime.Serialization.dll src\Updates.cs src\Guide.cs src\App.cs tests\Ui.cs
if errorlevel 1 goto failed
"bin\Ui.exe"
if errorlevel 1 goto failed
if /i not "%~1"=="probe" goto done
"%CSC%" /nologo /warnaserror /codepage:65001 /out:bin\Probe.exe %SOURCES% tests\Probe.cs
if errorlevel 1 goto failed
if "%~2"=="" (
  "bin\Probe.exe"
) else (
  "bin\Probe.exe" "%~2"
)
if errorlevel 1 goto failed
:done
popd
exit /b 0
:failed
popd
exit /b 1
