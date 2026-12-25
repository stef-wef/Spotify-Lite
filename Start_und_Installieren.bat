@echo off
chcp 65001 >nul
setlocal DisableDelayedExpansion
title Spotify Lite - Installation und Start
echo ================================================
echo         Spotify Lite - Installation
echo ================================================
echo.

set "DEST=%LOCALAPPDATA%\SpotifyLite\app"
set "SRC="
set "TEMP_EXT=%TEMP%\SpotifyLite_InstallSrc"
set "CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "WINMD=C:\Windows\System32\WinMetadata"
set "BASE=%~dp0"

if exist "%BASE%app\SpotifyOverlay.exe" (
    set "SRC=%BASE%app"
) else if exist "%BASE%Spotify Lite\app\SpotifyOverlay.exe" (
    set "SRC=%BASE%Spotify Lite\app"
) else if exist "%BASE%release\Spotify_Lite.zip" (
    echo [0/4] GitHub-Archiv erkannt - entpacke Installationspaket ...
    if exist "%TEMP_EXT%" rd /s /q "%TEMP_EXT%" >nul 2>&1
    mkdir "%TEMP_EXT%" >nul 2>&1
    set "SL_ZIP=%BASE%release\Spotify_Lite.zip"
    set "SL_EXT=%TEMP_EXT%"
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -LiteralPath $env:SL_ZIP -DestinationPath $env:SL_EXT -Force"
    if exist "%TEMP_EXT%\Spotify Lite\app" set "SRC=%TEMP_EXT%\Spotify Lite\app"
)

if not defined SRC (
    if exist "%BASE%app\src\Overlay.cs" set "SRC=%BASE%app"
)
if not defined SRC (
    if exist "%BASE%Spotify Lite\app\src\Overlay.cs" set "SRC=%BASE%Spotify Lite\app"
)
if not defined SRC (
    if exist "%BASE%src\Overlay.cs" set "SRC=%BASE%"
)

if not defined SRC (
    echo [FEHLER] Installationsdateien wurden in diesem Ordner nicht gefunden:
    echo          "%BASE%"
    echo.
    echo          Bitte die ZIP-Datei zuerst komplett entpacken:
    echo          Rechtsklick auf die ZIP -^> Alle extrahieren...
    echo.
    pause
    exit /b 1
)

echo [1/4] Beende laufende Spotify Lite Prozesse (falls aktiv) ...
taskkill /F /IM SpotifyOverlay.exe >nul 2>&1
taskkill /F /IM spotify_player.exe >nul 2>&1
timeout /t 1 /nobreak >nul

echo [2/4] Kopiere Dateien nach "%DEST%" ...
if not exist "%DEST%" mkdir "%DEST%"
if not exist "%DEST%\config" mkdir "%DEST%\config"
if not exist "%DEST%\cache" mkdir "%DEST%\cache"

if exist "%SRC%\SpotifyLite.ico" copy /Y "%SRC%\SpotifyLite.ico" "%DEST%\SpotifyLite.ico" >nul
if not exist "%DEST%\SpotifyLite.ico" if exist "%BASE%assets\SpotifyLite.ico" copy /Y "%BASE%assets\SpotifyLite.ico" "%DEST%\SpotifyLite.ico" >nul

if exist "%SRC%\spotify_player.exe" copy /Y "%SRC%\spotify_player.exe" "%DEST%\spotify_player.exe" >nul
if not exist "%DEST%\config\app.toml" if exist "%SRC%\config\app.toml" copy /Y "%SRC%\config\app.toml" "%DEST%\config\app.toml" >nul
if not exist "%DEST%\config\app.toml" if exist "%BASE%config\app.toml" copy /Y "%BASE%config\app.toml" "%DEST%\config\app.toml" >nul

rem Remove the old version first, so a failed copy can never be mistaken for a successful update
if exist "%DEST%\SpotifyOverlay.exe" del /f /q "%DEST%\SpotifyOverlay.exe" >nul 2>&1
if exist "%DEST%\SpotifyOverlay.exe" (
    echo [FEHLER] Die alte Version ist noch geoeffnet. Bitte Spotify Lite beenden
    echo          und dieses Fenster danach erneut starten.
    pause
    exit /b 1
)
if exist "%SRC%\SpotifyOverlay.exe" (
    copy /Y "%SRC%\SpotifyOverlay.exe" "%DEST%\SpotifyOverlay.exe" >nul
)

rem Fallback: if antivirus removed SpotifyOverlay.exe, compile it locally from Overlay.cs!
set "CSFILE="
if exist "%SRC%\src\Overlay.cs" set "CSFILE=%SRC%\src\Overlay.cs"
if not defined CSFILE if exist "%BASE%src\Overlay.cs" set "CSFILE=%BASE%src\Overlay.cs"
if not exist "%DEST%\SpotifyOverlay.exe" (
    if defined CSFILE if exist "%CSC%" (
        echo [!] SpotifyOverlay.exe fehlte - kompiliere direkt lokal ...
        "%CSC%" /nologo /target:winexe /platform:x86 /optimize+ /warn:4 /win32icon:"%DEST%\SpotifyLite.ico" /out:"%DEST%\SpotifyOverlay.exe" /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.FileSystem.dll /r:System.Runtime.dll /r:System.Runtime.InteropServices.WindowsRuntime.dll /r:"%WINMD%\Windows.Foundation.winmd" /r:"%WINMD%\Windows.Media.winmd" "%CSFILE%"
    )
)

if defined TEMP_EXT if exist "%TEMP_EXT%" rd /s /q "%TEMP_EXT%" >nul 2>&1

if not exist "%DEST%\SpotifyOverlay.exe" (
    echo [FEHLER] SpotifyOverlay.exe konnte nicht installiert werden.
    echo          Bitte pruefe, ob dein Antivirus die Datei blockiert hat.
    pause
    exit /b 1
)

if not exist "%DEST%\spotify_player.exe" (
    echo [WARNUNG] spotify_player.exe wurde nicht gefunden.
    echo           Bitte lade das fertige Komplettpaket herunter:
    echo           release\Spotify_Lite.zip
    echo.
)

echo [3/4] Erstelle Verknuepfungen (Desktop ^& Startmenue) ...
set "SL_DEST=%DEST%"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ws = New-Object -ComObject WScript.Shell; $d = $env:SL_DEST; foreach ($lp in @((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Spotify Lite.lnk'), (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Spotify Lite.lnk'))) { $s = $ws.CreateShortcut($lp); $s.TargetPath = (Join-Path $d 'SpotifyOverlay.exe'); $s.WorkingDirectory = $d; $s.IconLocation = (Join-Path $d 'SpotifyLite.ico') + ',0'; $s.Description = 'Spotify Lite starten'; $s.Save() }"

echo [4/4] Starte Spotify Lite ...
set "NEED_LOGIN=0"
if not exist "%DEST%\cache\d420a117a32841c2b3474932e49fb54b_token.json" set "NEED_LOGIN=1"
if not exist "%DEST%\cache\credentials.json" set "NEED_LOGIN=1"
if "%NEED_LOGIN%"=="1" (
    echo.
    echo ------------------------------------------------
    echo Starte Spotify Lite ^& oeffne Browser automatisch
    echo fuer den offiziellen Spotify-Login!
    echo (Hinweis: Spotify Premium wird benoetigt.^)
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
echo   Sleep-Timer, Fehlerprotokoll ^& Beenden
echo ================================================
timeout /t 5 >nul
endlocal
