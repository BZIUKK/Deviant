[CmdletBinding()]
param([Parameter(Mandatory)][string]$ScratchDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'ReVorbSource.ps1')
$root = Join-Path ([IO.Path]::GetFullPath($ScratchDirectory)) ('revorb-fixture-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$vendor = Join-Path $root 'vendor'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../tools/vendor/ReVorb') -Destination $vendor -Recurse
$first = Join-Path $root 'first.zip'
$second = Join-Path $root 'second.zip'
New-VendoredReVorbArchive $vendor $first
Assert-VendoredReVorbArchive $first
Set-Content -LiteralPath (Join-Path $vendor 'unrelated.txt') -Value 'not a build input'
New-VendoredReVorbArchive $vendor $second
Assert-VendoredReVorbArchive $second
if ((Get-FileHash -LiteralPath $first).Hash -ne (Get-FileHash -LiteralPath $second).Hash) { throw 'Unrelated input changed the staged archive' }
# Pre-existing destination must be replaced, including on Windows PowerShell 5.1.
Set-Content -LiteralPath $second -Value 'old archive'
New-VendoredReVorbArchive $vendor $second
Assert-VendoredReVorbArchive $second
if ((Get-FileHash -LiteralPath $first).Hash -ne (Get-FileHash -LiteralPath $second).Hash) { throw 'Archive overwrite changed the staged archive' }
function Assert-Rejected([scriptblock]$Action, [string]$Expected) {
    try { & $Action; throw 'Expected rejection did not happen' }
    catch { if ($_.Exception.Message -notlike "*$Expected*") { throw } }
}
Add-Content -LiteralPath (Join-Path $vendor 'revorb.cpp') -Value 'tampered'
Assert-Rejected { New-VendoredReVorbArchive $vendor (Join-Path $root 'tampered.zip') } 'Vendored ReVorb source hash mismatch: revorb.cpp'
if (Test-Path -LiteralPath (Join-Path $root 'tampered.zip')) { throw 'Tampered input produced an archive' }
Assert-Rejected { New-VendoredReVorbArchive $vendor $second } 'Vendored ReVorb source hash mismatch: revorb.cpp'
if ((Get-FileHash -LiteralPath $first).Hash -ne (Get-FileHash -LiteralPath $second).Hash) { throw 'Rejected input changed the existing archive' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../tools/vendor/ReVorb/revorb.cpp') -Destination (Join-Path $vendor 'revorb.cpp') -Force
# Use exact fixture-only path to test missing required dependency, not the source tree.
Move-Item -LiteralPath (Join-Path $vendor 'libvorbis/codec.h') -Destination (Join-Path $root 'removed-codec.h')
Assert-Rejected { New-VendoredReVorbArchive $vendor (Join-Path $root 'missing.zip') } 'Missing vendored ReVorb source: libvorbis/codec.h'
# Validate immutable archive receipt: an unexpected payload may never be sealed as vendored.
$bad = Join-Path $root 'bad.zip'
Copy-Item -LiteralPath $first -Destination $bad
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::Open($bad, [IO.Compression.ZipArchiveMode]::Update)
try { [void]$zip.CreateEntry('unexpected.txt') } finally { $zip.Dispose() }
Assert-Rejected { Assert-VendoredReVorbArchive $bad } 'Unexpected vendored ReVorb archive members'
Write-Output 'PASS exact source, deterministic local archive, harmless addition, existing destination overwrite, rejected overwrite preserves archive, tampered source, missing source, unexpected archive member'