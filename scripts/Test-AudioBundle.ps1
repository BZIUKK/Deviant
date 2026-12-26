[CmdletBinding()]
param([Parameter(Mandatory)][string] $Directory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Directory)
$manifest = Get-Content -LiteralPath (Join-Path $root 'manifest.json') -Raw | ConvertFrom-Json
$files = @{}
foreach ($entry in $manifest.files) {
    $name = $entry.file.Replace('\', '/')
    if ([IO.Path]::IsPathRooted($name) -or $name.Contains('..') -or $name.Contains(':') -or $files.ContainsKey($name)) {
        throw 'Unsafe or duplicate codec manifest path.'
    }
    $file = Join-Path $root $name
    if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $entry.sha256) {
        throw ('Codec bundle verification failed for ' + $name)
    }
    $files[$name] = $entry.sha256
}
foreach ($name in @('ffmpeg','vgmstream','ww2ogg','revorb','libogg','libvorbis')) {
    $component = @($manifest.components | Where-Object name -eq $name)
    if ($component.Count -ne 1 -or !$component[0].sourceArchive -or !$component[0].sourceSha256 -or
        $files[$component[0].sourceArchive] -ine $component[0].sourceSha256 -or !$files[$component[0].buildMaterial]) {
        throw ('Missing or mismatched source and build material for ' + $name)
    }
}
foreach ($name in @('ffmpeg/ffmpeg.exe','ffmpeg/ffprobe.exe','ffmpeg/config_components.h',
                    'ww2ogg/ww2ogg.exe','revorb/ReVorb.exe','vgmstream/vgmstream-cli.exe','vgmstream/libvorbis.dll')) {
    if (!$files[$name]) { throw ('Missing required audio tool file ' + $name) }
}
# Older sealed builds support files only. The admitted scratch streams require
# both FFmpeg pipe output and the binary stdout patch for ww2ogg.
$config = Get-Content -LiteralPath (Join-Path $root 'ffmpeg/config_components.h') -Raw
foreach ($feature in @('PIPE_PROTOCOL','FILE_PROTOCOL','LIBVORBIS_ENCODER','PCM_S16LE_ENCODER',
                       'VORBIS_DECODER','OGG_DEMUXER','WAV_DEMUXER','OGG_MUXER','WAV_MUXER')) {
    if ($config -notmatch ("(?m)^#define[ 	]+CONFIG_" + $feature + "[ 	]+1[ 	]*`r?$")) {
        throw ("The bundled FFmpeg lacks $feature. Rebuild the audio tools before publishing.")
    }
}
if (!$files['build/Patch-Ww2Ogg.ps1'] -or
    (Get-Content -LiteralPath (Join-Path $root 'build/Patch-Ww2Ogg.ps1') -Raw) -notmatch '\-\-stdout') {
    throw 'The bundled ww2ogg lacks the binary stdout patch. Rebuild the audio tools before publishing.'
}
