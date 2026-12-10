param(
    # A BtbN master build: release 9.1 decodes DTS:X only as its 7.1, master as 7.1.4 too.
    [string]$Release = 'autobuild-2026-12-10-15-30',
    [string]$Asset = 'ffmpeg-N-129786-g3166f4523b-win64-lgpl-shared.zip'
)

# Shared LGPL FFmpeg libraries for the Media Foundation engine and Spatial Sound: audio and bitmap
# subtitle decoding (TrueHD, DTS, PGS), MPEG-TS demuxing, MP4 subtitle reading and seek previews.
#
# The libraries' major versions must be the ones the FFmpeg.AutoGen package in
# Marquee.Playback.csproj binds (ffmpeg.LibraryVersionMap): avcodec 63, avformat 63, avutil 61,
# swresample 7. BtbN prunes old autobuilds; if this one is gone, pass a newer -Release and -Asset
# (or -Release latest -Asset ffmpeg-master-latest-win64-lgpl-shared.zip), and the check below
# refuses one whose majors have moved on.
$ErrorActionPreference = 'Stop'
$lib = Join-Path (Split-Path $PSScriptRoot -Parent) 'lib\ffmpeg'
$url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/$Release/$Asset"
$expected = 'avcodec-63.dll', 'avformat-63.dll', 'avutil-61.dll', 'swresample-7.dll'

$work = Join-Path ([IO.Path]::GetTempPath()) ("ffmpeg-" + [guid]::NewGuid())
New-Item -ItemType Directory $work | Out-Null
try {
    $archive = Join-Path $work $Asset
    Write-Host "Downloading $Asset ($Release)"
    Invoke-WebRequest $url -OutFile $archive -UseBasicParsing
    Expand-Archive $archive -DestinationPath $work

    $bin = Get-ChildItem $work -Recurse -Directory -Filter bin | Select-Object -First 1
    $missing = $expected | Where-Object { -not (Test-Path (Join-Path $bin.FullName $_)) }
    if ($missing) {
        throw "This build lacks $($missing -join ', '): its major versions don't match FFmpeg.AutoGen's. Update the package with it."
    }

    if (Test-Path $lib) { Remove-Item $lib -Recurse -Force }
    New-Item -ItemType Directory -Force $lib | Out-Null
    $expected | ForEach-Object { Copy-Item (Join-Path $bin.FullName $_) -Destination $lib }
    Set-Content (Join-Path $lib 'ffmpeg.version') "$Release $Asset"
    Get-ChildItem $lib | ForEach-Object { Write-Host "  $($_.Name)" }
}
finally {
    Remove-Item $work -Recurse -Force
}
