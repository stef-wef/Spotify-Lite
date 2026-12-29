# Publishes what package.ps1 has built: pushes the code and the ZIP first, then version.json with the
# address of the ZIP in exactly that commit. GitHub caches files on "main" for minutes, so an address on
# "main" can return the ZIP of another version (wrong checksum); the one of a commit never changes.
param([Parameter(Mandatory=$true)][string]$Message, [string]$Git = 'git')
$root = $PSScriptRoot
$enc = New-Object Text.UTF8Encoding($false)
$msgFile = Join-Path $env:TEMP 'spotify-lite-commit.txt'
function Invoke-Push([string]$text, [string[]]$paths) {
    [IO.File]::WriteAllText($msgFile, $text, $enc)
    & $Git -C $root add -- $paths
    & $Git -C $root commit -q -F $msgFile -- $paths
    if ($LASTEXITCODE -ne 0) { throw 'Commit fehlgeschlagen.' }
    & $Git -C $root push -q origin HEAD:main
    if ($LASTEXITCODE -ne 0) { throw 'Push fehlgeschlagen.' }
}
$manifestPath = Join-Path $root 'version.json'
$text = [IO.File]::ReadAllText($manifestPath)
$manifest = $text | ConvertFrom-Json
if ((Get-FileHash -LiteralPath (Join-Path $root 'release\Spotify_Lite.zip')).Hash -ne $manifest.sha256) { throw 'version.json passt nicht zur ZIP, zuerst package.ps1 starten.' }

Invoke-Push $Message @('.gitignore', 'LIESMICH.txt', 'README.md', 'build.bat', 'Start_und_Installieren.bat', 'package.ps1', 'publish.ps1', 'THIRD-PARTY-LICENSES.txt', 'assets/Inter-Regular.ttf', 'assets/Inter-SemiBold.ttf', 'release/Spotify_Lite.zip', 'src/Overlay.cs')
$commit = (& $Git -C $root rev-parse HEAD).Trim()
$url = "https://github.com/stef-wef/Spotify-Lite/raw/$commit/release/Spotify_Lite.zip"

[Net.ServicePointManager]::SecurityProtocol = 3072
$check = Join-Path $env:TEMP 'spotify-lite-check.zip'
(New-Object Net.WebClient).DownloadFile($url, $check)
$same = (Get-FileHash -LiteralPath $check).Hash -eq $manifest.sha256
Remove-Item -LiteralPath $check
if (-not $same) { throw 'Die hochgeladene ZIP hat eine andere Pruefsumme.' }

[IO.File]::WriteAllText($manifestPath, $text.Replace($manifest.zip_url, $url), $enc)
$trailer = [regex]::Match($Message, '(?m)^Co-Authored-By:.*$').Value
Invoke-Push "Release $($manifest.version) to the in-app updater`n`n$trailer`n" @('version.json')
"v$($manifest.version): $url"