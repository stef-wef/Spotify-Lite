# Spotify Lite

Ultra-leichtes, modernes Spotify-Overlay für Windows (~35 MB RAM statt ~1 GB beim offiziellen Desktop-Client). Läuft komplett ohne Browser/GPU-Last mit unsichtbarer Audio-Engine im Hintergrund.

## Download

Direkter Download (fertiges Komplettpaket, ohne Admin-Rechte):

**[Spotify_Lite_fuer_Freunde.zip herunterladen](https://github.com/stef-wef/Spotify-Lite/raw/main/release/Spotify_Lite_fuer_Freunde.zip)**

*(Hinweis: Du benötigst einen **Spotify Premium** Account. Alle Anmeldedaten bleiben 100 % lokal auf deinem eigenen PC.)*

## Installation (3 Schritte)

1. `Spotify_Lite_fuer_Freunde.zip` komplett **entpacken** *(Rechtsklick -> „Alle extrahieren...“)*
2. **`Start_und_Installieren.bat`** doppelt anklicken *(keine Admin-Rechte nötig)*
3. Im Browser einmal bei deinem eigenen Spotify-Konto anmelden und bestätigen — **fertig!**

## Features

- **Ultra-sparsam:** ~35 MB Private RAM (`SpotifyOverlay.exe`) + ~15 MB (`spotify_player.exe`), 0 % GPU-Last
- **Dynamische Album-Farben:** Passt Akzentfarbe, Glow, Rand, Buttons und Slider automatisch ans aktuelle Cover an *(im Tray abschaltbar)*
- **Playlists, Lieblingssongs, Zuletzt & Suche:** Echte abgerundete Cover-Thumbnails + persistente **Letzte Suchanfragen**
- **Flackerfreie Custom-UI:** Doppelt gepufferte Track-Liste, eigene dünne dunkle Scrollbar, interaktiver Seek-Balken, Shuffle & **`∞ Autoplay`** (reiht 5 ähnliche Songs automatisch ein)
- **Unsichtbare Audio-Engine:** Kein offenes Terminal-Fenster nötig; per-App WASAPI-Lautstärkeregler (verändert nur Spotify, nicht Spiel oder Discord)
- **GitHub Auto-Updater (v1.1.0):** Prüft beim Start automatisch (und jederzeit im Tray-Menü) auf neue Versionen und aktualisiert sich auf Wunsch selbst — Login, Playlists und Suchverlauf bleiben erhalten
- **Single-Instance & Kontowechsel:** Doppelklick auf die Verknüpfung holt das laufende Overlay nach vorne; Kontowechsel bequem über das Tray-Menü

## Steuerung & Hotkeys

- **`Alt + M`**: Overlay jederzeit ein-/ausblenden
- **Rechtsklick auf das Tray-Symbol** *(unten rechts bei der Uhr)*:
  - Overlay zeigen / verstecken (`Alt+M`)
  - Dynamische Album-Farben an/aus
  - Bei Spotify anmelden / Konto wechseln
  - Audio-Engine neu starten
  - Beenden
- **An Taskleiste anheften:** Rechtsklick auf das neue `Spotify Lite` Icon auf dem Desktop oder im Startmenü -> *An Taskleiste anheften*

## Selbst kompilieren

```bat
build.bat
```

Nutzt den in Windows integrierten .NET-Framework-C#-Compiler (`csc.exe`) — keine zusätzlichen SDKs nötig.

## Projektstruktur

```text
src/Overlay.cs                  Quellcode des C# WinForms Overlays
assets/SpotifyLite.ico          Multi-Auflösungs-Icon (16–256 px)
config/app.toml                 Standard-Konfiguration für spotify_player
release/Spotify_Lite_fuer_Freunde.zip  Fertiges Installationspaket
Start_und_Installieren.bat      1-Klick-Installer (ohne Admin)
build.bat                       Build-Skript für app\SpotifyOverlay.exe
LIESMICH.txt                    Kurzanleitung (Deutsch)
```

## Hinweis / Danksagung

Das Audio-Streaming im Hintergrund basiert auf dem Open-Source-Projekt [`spotify_player`](https://github.com/aome510/spotify-player) (MIT-Lizenz).

## Neue Version veröffentlichen (Auto-Update für alle)

1. `AppVersion` in `src/Overlay.cs` erhöhen (z. B. `1.2.0`) und mit `build.bat` kompilieren
2. `release/Spotify_Lite_fuer_Freunde.zip` aktualisieren
3. `version.json` anpassen (`version` + `notes`) und nach GitHub pushen
4. Alle installierten Clients erkennen das Update beim nächsten Start automatisch!

