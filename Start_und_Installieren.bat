@echo off
setlocal EnableDelayedExpansion
title Spotify Lite - Installation & Start
echo ================================================
echo         Spotify Lite - Installation
echo ================================================
echo.

set "DEST=%LOCALAPPDATA%\SpotifyLite\app"
set "SRC="
set "TEMP_EXT="
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if exist "%~dp0app\SpotifyOverlay.exe" (
    set "SRC=%~dp0app"
) else if exist "%~dp0Spotify Lite\app\SpotifyOverlay.exe" (
    set "SRC=%~dp0Spotify Lite\app"
) else if exist "%~dp0release\Spotify_Lite_fuer_Freunde.zip" (
    echo [0/3] GitHub-Archiv erkannt - entpacke Installationspaket ...
    set "TEMP_EXT=%TEMP%\SpotifyLite_InstallSrc"
    if exist "!TEMP_EXT!" rd /s /q "!TEMP_EXT!" >nul 2>&1
    mkdir "!TEMP_EXT!" >nul 2>&1
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -Path '%~dp0release\Spotify_Lite_fuer_Freunde.zip' -DestinationPath '!TEMP_EXT!' -Force"
    if exist "!TEMP_EXT!\Spotify Lite\app" set "SRC=!TEMP_EXT!\Spotify Lite\app"
)

if not defined SRC (
    if exist "%~dp0app\src\Overlay.cs" set "SRC=%~dp0app"
)
if not defined SRC (
    if exist "%~dp0Spotify Lite\app\src\Overlay.cs" set "SRC=%~dp0Spotify Lite\app"
)
if not defined SRC (
    if exist "%~dp0src\Overlay.cs" set "SRC=%~dp0"
)

if not defined SRC (
    echo [FEHLER] Installationsdateien wurden in diesem Ordner nicht gefunden:
    echo          %~dp0
    echo.
    echo          Bitte die ZIP-Datei zuerst komplett entpacken:
    echo          Rechtsklick auf die ZIP -^> Alle extrahieren...
    echo.
    pause
    exit /b 1
)

echo [1/3] Kopiere Dateien nach %DEST% ...
if not exist "%DEST%" mkdir "%DEST%"
if not exist "%DEST%\config" mkdir "%DEST%\config"
if not exist "%DEST%\cache" mkdir "%DEST%\cache"

if exist "!SRC!\SpotifyLite.ico" copy /Y "!SRC!\SpotifyLite.ico" "%DEST%\SpotifyLite.ico" >nul
if not exist "%DEST%\SpotifyLite.ico" if exist "%~dp0assets\SpotifyLite.ico" copy /Y "%~dp0assets\SpotifyLite.ico" "%DEST%\SpotifyLite.ico" >nul

if exist "!SRC!\spotify_player.exe" copy /Y "!SRC!\spotify_player.exe" "%DEST%\spotify_player.exe" >nul
if exist "!SRC!\config\app.toml" copy /Y "!SRC!\config\app.toml" "%DEST%\config\app.toml" >nul
if not exist "%DEST%\config\app.toml" if exist "%~dp0config\app.toml" copy /Y "%~dp0config\app.toml" "%DEST%\config\app.toml" >nul

if exist "!SRC!\SpotifyOverlay.exe" (
    copy /Y "!SRC!\SpotifyOverlay.exe" "%DEST%\SpotifyOverlay.exe" >nul
)

rem Fallback: if antivirus removed SpotifyOverlay.exe, compile it locally from Overlay.cs!
if not exist "%DEST%\SpotifyOverlay.exe" (
    set "CSFILE="
    if exist "!SRC!\src\Overlay.cs" set "CSFILE=!SRC!\src\Overlay.cs"
    if not defined CSFILE if exist "%~dp0src\Overlay.cs" set "CSFILE=%~dp0src\Overlay.cs"
    if defined CSFILE if exist "%CSC%" (
        echo [!] SpotifyOverlay.exe fehlte - kompiliere direkt lokal ...
        "%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:"%DEST%\SpotifyLite.ico" /out:"%DEST%\SpotifyOverlay.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll "!CSFILE!"
    )
)

if defined TEMP_EXT if exist "!TEMP_EXT!" rd /s /q "!TEMP_EXT!" >nul 2>&1

if not exist "%DEST%\SpotifyOverlay.exe" (
    echo [FEHLER] SpotifyOverlay.exe konnte nicht installiert werden.
    echo          Bitte pruefe, ob dein Antivirus die Datei blockiert hat.
    pause
    exit /b 1
)

echo [2/3] Erstelle Verknuepfungen (Desktop ^& Startmenue) ...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ws = New-Object -ComObject WScript.Shell; $d = Join-Path $env:LOCALAPPDATA 'SpotifyLite\app'; foreach ($lp in @((Join-Path $env:USERPROFILE 'Desktop\Spotify Lite.lnk'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Spotify Lite.lnk'))) { $s = $ws.CreateShortcut($lp); $s.TargetPath = (Join-Path $d 'SpotifyOverlay.exe'); $s.WorkingDirectory = $d; $s.IconLocation = (Join-Path $d 'SpotifyLite.ico') + ',0'; $s.Description = 'Spotify Lite starten'; $s.Save() }"

echo [3/3] Starte Spotify Lite ...
set "NEED_LOGIN=0"
if not exist "%DEST%\cache\d420a117a32841c2b3474932e49fb54b_token.json" set "NEED_LOGIN=1"
if not exist "%DEST%\cache\credentials.json" set "NEED_LOGIN=1"
if "!NEED_LOGIN!"=="1" (
    echo.
    echo ------------------------------------------------
    echo Starte Spotify Lite ^& oeffne Browser automatisch
    echo fuer den offiziellen Spotify-Login!
    echo (Hinweis: Spotify Premium wird benoetigt.)
    echo ------------------------------------------------
    echo.
    start "" "%DEST%\SpotifyOverlay.exe" --login
) else (
    start "" "%DEST%\SpotifyOverlay.exe"
)

echo ================================================
echo Fertig! Spotify Lite laeuft jetzt.
echo - Ein-/Ausblenden: Alt + M
echo - An Taskleiste anheften: Rechtsklick auf das
echo   Desktop- oder Startmenue-Icon -^> An Taskleiste anheften
echo - Rechtsklick aufs Tray-Symbol (bei der Uhr) fuer
echo   Album-Farben, Konto wechseln ^& Beenden
echo ================================================
timeout /t 5 >nul
endlocal