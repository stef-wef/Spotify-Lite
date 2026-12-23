@echo off
setlocal
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [FEHLER] .NET Framework 4.x csc.exe nicht gefunden: %CSC%
    exit /b 1
)
if not exist "%~dp0app" mkdir "%~dp0app"
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /warnaserror+ /win32icon:"%~dp0assets\SpotifyLite.ico" /out:"%~dp0app\SpotifyOverlay.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.FileSystem.dll "%~dp0src\Overlay.cs"
if errorlevel 1 (
    echo [FEHLER] Kompilierung fehlgeschlagen.
    exit /b 1
)
echo Fertig: app\SpotifyOverlay.exe wurde erfolgreich kompiliert (0 Warnungen).
endlocal
