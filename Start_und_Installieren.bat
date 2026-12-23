@echo off
setlocal
title Spotify Lite - Installation & Start
echo ================================================
echo         Spotify Lite - Installation
echo ================================================
echo.

set "SRC=%~dp0app"
set "DEST=%LOCALAPPDATA%\SpotifyLite\app"

if not exist "%SRC%\SpotifyOverlay.exe" (
    echo [FEHLER] Bitte die ZIP-Datei zuerst komplett entpacken!
    echo          (Rechtsklick auf die ZIP -> Alle extrahieren)
    echo.
    pause
    exit /b 1
)

echo [1/3] Kopiere Dateien nach %DEST% ...
if not exist "%DEST%" mkdir "%DEST%"
if not exist "%DEST%\config" mkdir "%DEST%\config"
if not exist "%DEST%\cache" mkdir "%DEST%\cache"

copy /Y "%SRC%\SpotifyOverlay.exe" "%DEST%\SpotifyOverlay.exe" >nul
copy /Y "%SRC%\SpotifyLite.ico" "%DEST%\SpotifyLite.ico" >nul
copy /Y "%SRC%\spotify_player.exe" "%DEST%\spotify_player.exe" >nul
copy /Y "%SRC%\config\app.toml" "%DEST%\config\app.toml" >nul

echo [2/3] Erstelle Verknuepfungen (Desktop & Startmenue) ...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ws = New-Object -ComObject WScript.Shell; $d = Join-Path $env:LOCALAPPDATA 'SpotifyLite\app'; foreach ($lp in @((Join-Path $env:USERPROFILE 'Desktop\Spotify Lite.lnk'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Spotify Lite.lnk'))) { $s = $ws.CreateShortcut($lp); $s.TargetPath = (Join-Path $d 'SpotifyOverlay.exe'); $s.WorkingDirectory = $d; $s.IconLocation = (Join-Path $d 'SpotifyLite.ico') + ',0'; $s.Description = 'Spotify Lite starten'; $s.Save() }"

echo [3/3] Pruefe Spotify-Login ...
if not exist "%DEST%\cache\d420a117a32841c2b3474932e49fb54b_token.json" (
    echo.
    echo ------------------------------------------------
    echo Dein Browser oeffnet sich gleich fuer den offiziellen
    echo Spotify-Login. Einmal einloggen und bestaetigen!
    echo (Hinweis: Spotify Premium wird benoetigt.)
    echo ------------------------------------------------
    echo.
    "%DEST%\spotify_player.exe" -c "%DEST%\config" -C "%DEST%\cache" authenticate
    echo.
)

echo Starte Spotify Lite ...
start "" "%DEST%\SpotifyOverlay.exe"
echo.
echo ================================================
echo Fertig! Spotify Lite laeuft jetzt.
echo - Ein-/Ausblenden: Alt + M
echo - An Taskleiste anheften: Rechtsklick auf das
echo   Desktop- oder Startmenue-Icon -> An Taskleiste anheften
echo - Rechtsklick aufs Tray-Symbol (bei der Uhr) fuer
echo   Album-Farben, Konto wechseln & Beenden
echo ================================================
timeout /t 5 >nul
endlocal
