@echo off
setlocal
rem Builds the signed Android app: publish\MultiServerManager.apk
rem Needs the .NET 10 SDK with the "android" workload (dotnet workload install android) and a JDK (comes with Visual Studio's Android tools).
rem The signing key is created once in %USERPROFILE%\.esm-android and must be kept: updates of the app need the same key.
cd /d "%~dp0"

set "KEYDIR=%USERPROFILE%\.esm-android"
set "KEYSTORE=%KEYDIR%\esm-release.keystore"
set "PASSFILE=%KEYDIR%\keystore.pass"

set "JDK="
if defined JAVA_HOME if exist "%JAVA_HOME%\bin\keytool.exe" set "JDK=%JAVA_HOME%"
if not defined JDK for /d %%D in ("%ProgramFiles%\Android\openjdk\jdk-*" "%ProgramFiles%\Microsoft\jdk-*") do if exist "%%~D\bin\keytool.exe" set "JDK=%%~D"
if not defined JDK (
  echo Kein JDK gefunden. Bitte JAVA_HOME setzen. / No JDK found. Please set JAVA_HOME.
  goto :fail
)

if not exist "%KEYSTORE%" (
  echo Erzeuge den Signaturschluessel in %KEYDIR% ...
  if not exist "%KEYDIR%" mkdir "%KEYDIR%"
  powershell -NoProfile -Command "$b=[byte[]]::new(24); [Security.Cryptography.RandomNumberGenerator]::Fill($b); [IO.File]::WriteAllText($env:PASSFILE, ([Convert]::ToBase64String($b) -replace '[+/=]','x'))"
  "%JDK%\bin\keytool.exe" -genkeypair -keystore "%KEYSTORE%" -storetype PKCS12 -alias esm -keyalg RSA -keysize 4096 -validity 36500 -storepass:file "%PASSFILE%" -keypass:file "%PASSFILE%" -dname "CN=Multi Server Manager RM" -noprompt
  if errorlevel 1 goto :fail
)

rem the signing tool cannot read a password file from a path with spaces: hand it over in the environment of this build only
set /p ESM_KS_PASS=<"%PASSFILE%"
if exist "publish\android-build" rmdir /s /q "publish\android-build"
if exist "src\Esm.Android\bin\Release" rmdir /s /q "src\Esm.Android\bin\Release"
if exist "src\Esm.Android\obj\Release" rmdir /s /q "src\Esm.Android\obj\Release"
dotnet publish src\Esm.Android\Esm.Android.csproj -c Release -f net10.0-android -o publish\android-build ^
  "-p:JavaSdkDirectory=%JDK%" -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=%KEYSTORE%" -p:AndroidSigningKeyAlias=esm ^
  -p:AndroidSigningKeyPass=env:ESM_KS_PASS -p:AndroidSigningStorePass=env:ESM_KS_PASS
if errorlevel 1 goto :fail
copy /y "publish\android-build\io.github.raffman180.multiservermanager-Signed.apk" "publish\MultiServerManager.apk" >nul
if errorlevel 1 goto :fail
echo.
echo Fertig / Done: publish\MultiServerManager.apk
exit /b 0

:fail
echo.
echo Build fehlgeschlagen / build failed.
exit /b 1
