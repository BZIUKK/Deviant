# Exact source inputs for the local ReVorb build. Unknown vendor files are not build inputs.
function Get-ReVorbSourcePins {
    [ordered]@{
        'revorb.cpp' = '1c4012784adde89ae2a480d0a9e3183e328bc10470dda778f7aae959c473984b'
        'revorb.h' = 'd2d6751eb029be060b3143085c39ea22588f7598f573425bf6fa65d01912494d'
        'libogg/ogg.h' = 'c90bea78087e461379614fbe4ff2ea3a39cedfa22c06841103f25930e27109e8'
        'libogg/os_types.h' = '5b9b8e053391f9dd7678b514353e1e0e1482a8f1d7432e707bcf73ce16d613bc'
        'libvorbis/codec.h' = '63fdde5c9685aeb587520d93b1b1e8e186a1779158385f21cd9114876f387443'
        'README.md' = '3e13ee7db648808f4dc4b5b5cdc778ce00e5fd944b72fb630bd0710a8e707af9'
        'COPYING-libogg.txt' = 'd2ab5758336489da61c12cc5bb757da5339c4ae9001f9bb0562b4370249af814'
        'COPYING-libvorbis.txt' = 'ec1815db59fcd302846df949d7424876cb2e2dc5ed1606c5fb0b36787b1cf43a'
        'PROVENANCE.md' = 'db2567a66b1d8307d60a2a9da0bce54c3ec6b983144e9a3932342cd5916f4a35'
    }
}
function Get-ReVorbByteHash([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}
function New-VendoredReVorbArchive([string]$VendorDirectory, [string]$ArchivePath) {
    $root = [IO.Path]::GetFullPath($VendorDirectory)
    $destination = [IO.Path]::GetFullPath($ArchivePath)
    $pins = Get-ReVorbSourcePins
    foreach ($name in @('', 'libogg', 'libvorbis')) {
        $directory = if ($name) { Join-Path $root $name } else { $root }
        if (!(Test-Path -LiteralPath $directory -PathType Container)) { throw "Missing vendored ReVorb directory: $name" }
        if ((Get-Item -LiteralPath $directory -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unsafe vendored ReVorb directory: $name" }
    }
    $verified = [ordered]@{}
    foreach ($name in $pins.Keys) {
        $file = Join-Path $root $name
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing vendored ReVorb source: $name" }
        $item = Get-Item -LiteralPath $file -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt 65536) { throw "Unsafe vendored ReVorb source: $name" }
        $bytes = [IO.File]::ReadAllBytes($file)
        if ((Get-ReVorbByteHash $bytes) -cne $pins[$name]) { throw "Vendored ReVorb source hash mismatch: $name" }
        $verified[$name] = $bytes
    }
    if ((Test-Path -LiteralPath $destination) -and ((Get-Item -LiteralPath $destination -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe ReVorb archive destination' }
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $prefix = 'ReVorb-3b69589891a2200feb16beb9f082d31afed18044/'
    $temporary = $destination + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        $stream = [IO.File]::Open($temporary, [IO.FileMode]::CreateNew)
        try {
            $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
            try {
                foreach ($name in $verified.Keys) {
                    $entry = $zip.CreateEntry($prefix + $name, [IO.Compression.CompressionLevel]::NoCompression)
                    $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                    $output = $entry.Open()
                    try { $bytes = $verified[$name]; $output.Write($bytes, 0, $bytes.Length) }
                    finally { $output.Dispose() }
                }
            } finally { $zip.Dispose() }
        } finally { $stream.Dispose() }
        Assert-VendoredReVorbArchive $temporary
        if ($PSVersionTable.PSVersion.Major -ge 6) {
            [IO.File]::Move($temporary, $destination, $true)
        } else {
            Move-Item -LiteralPath $temporary -Destination $destination -Force
        }
    } finally {
        if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary }
    }
}
function Assert-VendoredReVorbArchive([string]$ArchivePath) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $pins = Get-ReVorbSourcePins
    $prefix = 'ReVorb-3b69589891a2200feb16beb9f082d31afed18044/'
    $archive = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($ArchivePath))
    try {
        if ($archive.Entries.Count -ne $pins.Count) { throw 'Unexpected vendored ReVorb archive members' }
        foreach ($name in $pins.Keys) {
            $entries = @($archive.Entries | Where-Object FullName -ceq ($prefix + $name))
            if ($entries.Count -ne 1 -or $entries[0].Length -gt 65536) { throw "Invalid vendored ReVorb archive member: $name" }
            $input = $entries[0].Open()
            $memory = [IO.MemoryStream]::new()
            try {
                $input.CopyTo($memory)
                if ((Get-ReVorbByteHash $memory.ToArray()) -cne $pins[$name]) { throw "Vendored ReVorb archive hash mismatch: $name" }
            } finally { $input.Dispose(); $memory.Dispose() }
        }
    } finally { $archive.Dispose() }
}