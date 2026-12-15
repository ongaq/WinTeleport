@echo off
rem Uses the C# compiler bundled with Windows (.NET Framework 4.8). No SDK required.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set OPT=/nologo /codepage:65001 /platform:x64 /optimize+ /warn:4 /win32manifest:src\app.manifest /win32icon:src\app.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll
if not exist bin mkdir bin
if /i "%~1"=="test" goto test
"%CSC%" %OPT% /target:winexe /main:WinTeleport.Program /out:bin\WinTeleport.exe src\*.cs
if errorlevel 1 goto failed
echo OK: bin\WinTeleport.exe
exit /b 0
:test
"%CSC%" %OPT% /target:exe /main:WinTeleport.Tests /out:bin\Tests.exe src\*.cs tests\*.cs
if errorlevel 1 goto failed
bin\Tests.exe
if errorlevel 1 goto failed
exit /b 0
:failed
exit /b 1
