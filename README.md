# Spotify Lite

> **Direkt herunterladen, entpacken, installieren — fertig!**
>
> ### 👉 [Spotify_Lite.zip herunterladen](https://github.com/stef-wef/Spotify-Lite/raw/main/release/Spotify_Lite.zip)

Ultra-leichtes, modernes Spotify-Overlay für Windows (~35 MB RAM statt ~1 GB beim offiziellen Desktop-Client). Läuft komplett ohne Browser/GPU-Last mit unsichtbarem Player im Hintergrund.

*(Hinweis: Du benötigst einen **Spotify Premium** Account. Alle Anmeldedaten bleiben 100 % lokal auf deinem eigenen PC.)*

---

## Installation (3 Schritte)

1. Oben auf **[Spotify_Lite.zip herunterladen](https://github.com/stef-wef/Spotify-Lite/raw/main/release/Spotify_Lite.zip)** klicken und die ZIP-Datei komplett **entpacken** *(Rechtsklick → „Alle extrahieren...“)*
2. **`Start_und_Installieren.bat`** doppelt anklicken *(keine Admin-Rechte nötig; aktualisiert auch bestehende Installationen automatisch)*
3. Im Browser bei deinem eigenen Spotify-Konto anmelden und bestätigen *(2 kurze Bestätigungen: Playlists + Player)* — **fertig!**

---

## Features

- **Ultra-sparsam:** ~35 MB Private RAM (`SpotifyOverlay.exe`) + ~15 MB (`spotify_player.exe`), 0 % GPU-Last
- **Zuverlässige Audio-Ausgabe:** Wählt automatisch deinen PC (`Spotify Lite`) als aktives Gerät, hebt versehentliche Stummschaltung auf und erneuert Spotify-Tokens automatisch
- **Dynamische Album-Farben:** Beim Songwechsel blenden Cover und Farben weich über, dazu läuft eine Lichtwelle durchs Overlay. Passt Akzentfarbe, Glow, Rand, Buttons und Slider automatisch ans aktuelle Cover an *(im Menü `⋯` unter `Farben vom Albumcover` abschaltbar)*
- **Playlists, Lieblingssongs, Zuletzt & Suche:** Lange Listen werden vollständig geladen (bis 10'000 Titel), mit echten abgerundeten Cover-Thumbnails + gespeicherten **Letzten Suchanfragen**
- **Herz & Playlists:** Laufenden Song mit dem Herz speichern oder mit dem Plus direkt in eine eigene Playlist legen (Auswahl mit Covern), jeden anderen Song per Rechtsklick. Ein Häkchen zeigt, in welchen Playlists der Song schon ist, ein Klick darauf entfernt ihn dort
- **Mini-Ansicht:** Ohne Maus schrumpft das Overlay weich auf Cover, Titel und Fortschritt, beim Darüberfahren kommen die Knöpfe zurück *(im Menü `⋯` abschaltbar)*
- **Playlists mit einem Klick:** Ein Klick aufs Cover spielt die Playlist ab, ein Klick daneben öffnet sie. Zuletzt gespielte oder mit neuen Songs ergänzte Playlists stehen oben
- **Suche beim Tippen:** Songs oder Playlists erscheinen ohne Enter, dazu der Suchverlauf. In jeder geöffneten Playlist filtert die **Lupe** nach Titel und Künstler
- **Warteschlange:** Mit dem Listen-Symbol oben sehen, was als Nächstes läuft, direkt dorthin springen, Songs mit gedrückter Maustaste umsortieren und per Rechtsklick als Nächstes einreihen
- **Repeat, Gerätewahl & Sleep-Timer:** Einen Song einmal (Klick) oder immer wieder (Doppelklick) wiederholen, ganze Playlist per Rechtsklick, auf PC oder Handy abspielen, nach 15 bis 90 Minuten oder am Songende stoppen
- **Songtext:** Das Mikrofon neben dem Herz zeigt die vorige, die aktuelle und die nächste Zeile im Takt der Musik, auch in der Mini-Ansicht *(die Texte kommen von [lrclib.net](https://lrclib.net); nur solange sie eingeschaltet sind, gehen dafür Titel, Künstler, Album und Länge des Songs dorthin. Nicht jeder Song hat einen Text)*
- **Equalizer:** 10 Regler, 15 fertige Einstellungen, eigene Profile speichern und als Code oder Datei teilen *(im Menü `⋯` unter `Equalizer...`; wirkt auf die Musik, die Spotify Lite auf diesem PC abspielt, ab Windows 10 Version 2004, nicht auf Handy, Lautsprecher oder die normale Spotify-App)*
- **Medientasten:** Play/Pause, Weiter und Zurück von Tastatur, Maus oder Headset steuern die Musik, auch wenn das Overlay versteckt ist *(mit Soloist: beigetragen von [AimceptionGian](https://github.com/AimceptionGian))*
- **Anpassbar:** Grösse stufenlos an einer Ecke ziehen, heller oder dunkler Modus, eigene Tastenkürzel, Start beim Einschalten des PCs, alle Songs gleich laut oder unverändert
- **Deutsch & Englisch:** Richtet sich nach der Sprache von Windows (English on every PC that is not set to German)
- **Lossless:** Mit Soloist, dem kleinen Player von Spotify, bis 24 Bit *(im Menü `⋯` unter `Lossless...`; dort steht auch, in welcher Qualität der laufende Song wirklich ankommt. Ist er Lossless, steht es oben unter dem Künstler. Braucht Spotify Premium mit Lossless und mehr Internet. Spotify Lite kann es danach nicht wieder zurückstellen. Der normale Player spielt 320 kbit/s)*
- **Playlists sortieren:** Neu oder alt hinzugefügt zuerst, nach Titel oder Künstler, auch bei den Lieblingssongs. Ein Klick auf einen Song spielt in dieser Reihenfolge weiter *(bis zu 100 Songs am Stück)*. Die Playlist bei Spotify bleibt, wie sie ist
- **Jam mit Freunden:** Den Link aus der Spotify-App kopieren, Spotify Lite übernimmt ihn und teilt ihn mit einem Klick *(den Jam selbst kann nur die Spotify-App starten)*. Den Link zu einem Song gibt es per Rechtsklick
- **Flackerfreie Custom-UI:** Doppelt gepufferte Track-Liste, eigene dünne dunkle Scrollbar, flüssiger Seek-Balken, Shuffle & **`∞ Ähnliche Songs`** *(spielt nach dem letzten Song passende Musik weiter)*
- **Unsichtbarer Player:** Kein offenes Terminal-Fenster nötig; Lautstärkeregler, auch mit dem Mausrad (verändert nur Spotify, nicht Spiel oder Discord)
- **GitHub Auto-Updater:** Zeigt vor dem Laden, was neu ist. Prüft jedes Paket per SHA-256-Prüfsumme und startet die App danach in jedem Fall wieder. Sucht beim Start automatisch (und jederzeit im Menü `⋯`) auf neue Versionen — Login, Playlists und Suchverlauf bleiben erhalten
- **Eingebautes Debugging:** Rechtsklick auf das Tray-Symbol → **`Fehlerprotokoll öffnen`** zeigt direkt Status, API-Meldungen und die letzten Zeilen des Players

---

## Steuerung & Hotkeys

- **`Alt + M`**: Overlay jederzeit ein-/ausblenden *(änderbar, weitere Kürzel für Play, Skip, Lautstärke und Herz im Menü unter `Tastenkürzel...`)*
- **Rechtsklick auf einen Song**: Als Nächstes abspielen, zu Playlist oder Lieblingssongs hinzufügen, aus der offenen Playlist entfernen, Link kopieren
- **`⋯` im Overlay**: Anmelden und Abmelden, heller Modus, Equalizer, Lossless, Jam, Tastenkürzel, Start beim Einschalten des PCs, Farben vom Albumcover, Hilfe bei fehlendem Ton, Player neu starten und Updates
- **Ecke ziehen**: Overlay grösser oder kleiner machen
- **Mausrad über dem Lautstärkeregler**: lauter oder leiser
- **Rechtsklick auf das Tray-Symbol** *(unten rechts bei der Uhr)*:
  - Widget zeigen / verstecken (`Alt+M`)
  - Sleep-Timer
  - Player neu starten
  - **Fehlerprotokoll öffnen**
  - Beenden
- **An Taskleiste anheften:** Rechtsklick auf das `Spotify Lite` Icon auf dem Desktop oder im Startmenü → *An Taskleiste anheften*

---

## Fehlerbehebung (falls kein Ton / Songs überspringen)

Am schnellsten hilft im Menü `⋯` der Punkt **`Hilfe, wenn kein Ton kommt...`**. Spotify sperrt den eingebauten Player für einen Teil der Konten, dort stehen zwei Wege, mit denen trotzdem Musik läuft.

1. **Spotify Premium prüfen:** Spotify erlaubt Audio-Streaming über Drittanbieter-Engines nur mit einem aktiven **Spotify Premium** Account.
2. **Lossless-Qualität deaktivieren (nur beim normalen Player, nicht mit Soloist):** Falls in der offiziellen Spotify-App (Handy/Desktop) **Lossless** aktiviert ist, bitte auf **Sehr hoch (320 kbit/s)** umstellen — sonst kann Spotify die Audio-Entschlüsselung ablehnen und Lieder werden nach wenigen Sekunden übersprungen.
3. **Windows-Audioformat:** In den Windows Sound-Einstellungen *(Geräteeigenschaften → Erweitert)* **16-Bit / 44100 Hz** oder **48000 Hz** wählen, falls der Player das Gerät ablehnt.
4. **Ad-Blocker / Pi-hole / VPN:** Sicherstellen, dass `*.spotify.com` (insbesondere `ap-*.spotify.com` und `spclient.spotify.com`) nicht blockiert wird.
5. **Fehlerprotokoll öffnen:** Rechtsklick aufs Tray-Symbol → **`Fehlerprotokoll öffnen`** und bei Bedarf teilen — enthält keine Passwörter oder Login-Tokens.

---

## Deinstallieren

1. Im Menü `⋯` **`Beim Einschalten des PCs starten`** ausschalten, danach **`Abmelden`**
2. Spotify Lite beenden *(Rechtsklick auf das Tray-Symbol)*
3. Den Ordner `%LOCALAPPDATA%\SpotifyLite` und die Verknüpfungen auf dem Desktop und im Startmenü löschen

---

## Projektstruktur (für Entwickler)

```text
release/Spotify_Lite.zip               Fertiges 1-Klick-Installationspaket
Start_und_Installieren.bat             1-Klick-Installer (auch für GitHub-ZIP)
version.json                           Auto-Update-Manifest
src/Overlay.cs                         Quellcode des C# WinForms Overlays
assets/SpotifyLite.ico                 Multi-Auflösungs-Icon (16–256 px)
assets/Inter-*.ttf                     Schrift Inter, wird in die EXE eingebaut
config/app.toml                        Standard-Konfiguration für spotify_player
build.bat                              Kompiliert app\SpotifyOverlay.exe (csc.exe, /warn:4 /warnaserror+)
package.ps1                            Baut EXE, Release-ZIP und version.json (inkl. Prüfsumme)
publish.ps1                            Veröffentlicht das gebaute Release (Code, ZIP, danach version.json)
THIRD-PARTY-LICENSES.txt               Lizenzen von spotify_player und der Schrift Inter
LIESMICH.txt                           Kurzanleitung (Deutsch)
```

### Selbst kompilieren

```bat
build.bat
```

Nutzt den in Windows integrierten .NET-Framework-C#-Compiler (`csc.exe`) — keine zusätzlichen SDKs nötig.

## Hinweis / Danksagung

Das Audio-Streaming im Hintergrund basiert auf dem Open-Source-Projekt [`spotify_player`](https://github.com/aome510/spotify-player) (MIT-Lizenz, siehe `THIRD-PARTY-LICENSES.txt`). Die Schrift ist [Inter](https://github.com/rsms/inter) von Rasmus Andersson (SIL Open Font License).
