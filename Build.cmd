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
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /warnaserror /codepage:65001 /out:bin\UULink.exe src\App.cs src\Bridge.cs src\Protocol.cs src\Resolver.cs src\Routes.cs
set "result=%errorlevel%"
popd
exit /b %result%
