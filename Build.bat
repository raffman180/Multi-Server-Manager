@echo off
rem Baut den Multi Server Manager: erst die Tests, dann eine einzelne EXE in "publish".
rem Builds the manager: tests first, then a single EXE in "publish".
setlocal
cd /d "%~dp0"

echo [1/2] Tests ...
dotnet test tests\Esm.Tests\Esm.Tests.csproj -c Release --filter "Category!=RealServer" -nologo -v q || goto :fail

echo [2/2] EXE ...
rem Self-contained: laeuft ohne installiertes .NET (fuer Nexusmods). Fuer eine kleine EXE (braucht .NET 10 Desktop Runtime):
rem   --self-contained false  und die Zeile mit EnableCompressionInSingleFile weglassen.
dotnet publish src\Esm.App\Esm.App.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true ^
  -p:DebugType=none -o "src\Esm.App\obj\multi-publish" -nologo -v q || goto :fail

if not exist "publish" mkdir "publish" || goto :fail
copy /y "src\Esm.App\obj\multi-publish\Multi Server Manager.exe" "publish\Multi Server Manager.exe" >nul || goto :fail

echo.
echo Fertig / Done: "%~dp0publish\Multi Server Manager.exe"
if not "%1"=="--no-pause" pause
exit /b 0

:fail
echo.
echo Build fehlgeschlagen / build failed.
if not "%1"=="--no-pause" pause
exit /b 1
