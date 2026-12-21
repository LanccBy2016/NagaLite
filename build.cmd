@echo off
setlocal
cd /d "%~dp0"
dotnet build NagaLite.csproj -c Release -v:minimal
if errorlevel 1 exit /b 1
echo Build OK: NagaLite.exe
