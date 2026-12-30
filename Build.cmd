@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Windows .NET Framework compiler not found.
  popd
  exit /b 1
)
if not exist "bin\" mkdir "bin"
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /warnaserror /codepage:65001 /win32manifest:src\app.manifest /resource:docs\codex.txt,codex.txt /resource:LICENSE,LICENSE /out:bin\UULink.exe /reference:System.Runtime.Serialization.dll src\Updates.cs src\Guide.cs src\App.cs src\Bridge.cs src\Protocol.cs src\Resolver.cs src\Routes.cs src\Diagnostics.cs src\NetworkState.cs
set "result=%errorlevel%"
popd
exit /b %result%
