# Builds the release: compiles the overlay, packs release\Spotify_Lite.zip and writes
# version.json with the matching SHA-256. The version comes from AppVersion in src\Overlay.cs.
# spotify_player.exe is taken from the existing release ZIP unless -PlayerExe is given.
param([string]$PlayerExe = '', [string]$Notes = '', [string]$NotesEn = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = $PSScriptRoot
$zip = Join-Path $root 'release\Spotify_Lite.zip'
$enc = New-Object Text.UTF8Encoding($false)

& (Join-Path $root 'build.bat')
if ($LASTEXITCODE -ne 0) { throw 'Build fehlgeschlagen.' }

$player = Join-Path $root 'app\spotify_player.exe'
if ($PlayerExe) { Copy-Item -LiteralPath $PlayerExe -Destination $player -Force }
elseif (-not (Test-Path -LiteralPath $player)) {
    $old = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $old.Entries | Where-Object { $_.Name -eq 'spotify_player.exe' } | Select-Object -First 1
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $player, $true)
    } finally { $old.Dispose() }
}

$files = [ordered]@{
    'Start_und_Installieren.bat' = 'Start_und_Installieren.bat'
    'LIESMICH.txt'               = 'LIESMICH.txt'
    'THIRD-PARTY-LICENSES.txt'   = 'THIRD-PARTY-LICENSES.txt'
    'app/SpotifyOverlay.exe'     = 'app\SpotifyOverlay.exe'
    'app/spotify_player.exe'     = 'app\spotify_player.exe'
    'app/SpotifyLite.ico'        = 'assets\SpotifyLite.ico'
    'app/config/app.toml'        = 'config\app.toml'
    'app/src/Overlay.cs'         = 'src\Overlay.cs'
}
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
$new = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($name in $files.Keys) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($new, (Join-Path $root $files[$name]), "Spotify Lite/$name", 'Optimal')
    }
} finally { $new.Dispose() }

$source = [IO.File]::ReadAllText((Join-Path $root 'src\Overlay.cs'))
$version = [regex]::Match($source, 'AppVersion = "([\d.]+)"').Groups[1].Value
$manifestPath = Join-Path $root 'version.json'
$last = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
if (-not $Notes) { $Notes = $last.notes; $NotesEn = [string]$last.notes_en }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = "{`n  `"version`": `"$version`",`n" +
    "  `"zip_url`": `"https://github.com/stef-wef/Spotify-Lite/raw/main/release/Spotify_Lite.zip?v=$version`",`n" +
    "  `"sha256`": `"$hash`",`n  `"notes`": $($Notes | ConvertTo-Json),`n  `"notes_en`": $($NotesEn | ConvertTo-Json)`n}`n"
[IO.File]::WriteAllText($manifestPath, $manifest, $enc)
Write-Output "Release v$version gepackt: $hash"