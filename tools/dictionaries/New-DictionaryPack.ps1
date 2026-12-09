#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Base', 'Technical')][string]$Kind,
    [string]$DictionaryDirectory,
    [string]$OutputPath,
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$projectDictionaryRoot = (Resolve-Path (Join-Path $repository 'Resources/Dictionaries')).Path
if (-not $DictionaryDirectory) {
    $DictionaryDirectory = if ($Kind -eq 'Base') { Join-Path $projectDictionaryRoot 'base' } else { $projectDictionaryRoot }
}
$root = (Resolve-Path -LiteralPath $DictionaryDirectory).Path
if ($Kind -eq 'Base') {
    $id = 'language.base'
    $packName = 'base.lwdpack'
    $names = @('en_US.txt', 'ru_RU.txt')
    $license = Join-Path $root 'LICENSE.txt'
    $provenance = 'docs/porting/baseline-dictionary-approval.md'
    $limit = 16MB
} else {
    $id = 'technical.general'
    $packName = 'technical.lwdpack'
    $names = @('technical-en.txt', 'technical-ru.txt', 'technical-protected.txt')
    if ([string]::Equals($root, $projectDictionaryRoot, [StringComparison]::OrdinalIgnoreCase)) {
        $license = Join-Path $repository 'license/Laywerty/LICENSE.txt'
        $provenance = 'docs/porting/dictionary-pack-format.md'
    } else {
        $license = Join-Path $root 'LICENSE.txt'
        $provenance = 'user-supplied local data'
    }
    $limit = 1MB
}
if (-not $OutputPath) { $OutputPath = Join-Path $root $packName }
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$files = [ordered]@{}

function Read-Input([string]$path, [int]$maxSize) {
    $file = Get-Item -LiteralPath $path
    if ($file -isnot [IO.FileInfo] -or $file.Length -gt $maxSize -or
        ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Invalid dictionary input: $path"
    }
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    [void]$utf8.GetCharCount($bytes)
    return ,$bytes
}

foreach ($name in $names) { $files[$name] = Read-Input (Join-Path $root $name) $limit }
$files['LICENSE.txt'] = Read-Input $license $limit
if ($files['LICENSE.txt'].Length -eq 0) { throw 'Dictionary license is empty.' }
if ($Kind -eq 'Base' -and ($files['en_US.txt'].Length -eq 0 -or $files['ru_RU.txt'].Length -eq 0)) {
    throw 'Both base dictionary inputs are required.'
}
if ($Kind -eq 'Base' -and (
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$files['en_US.txt'])) -cne '7F11C501252C1C077FBE49A97414142F459B3668617878FDE8FD19FFADFCF9BF' -or
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$files['ru_RU.txt'])) -cne 'DFA32A50A6A3D93CBEDDF4E279614D616D4ECFE0F82562A751D24F0D952885F6')) {
    $provenance = 'user-supplied local data'
}

function Get-Metadata {
    foreach ($name in $files.Keys) {
        [ordered]@{
            name = $name
            size = $files[$name].Length
            sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([byte[]]$files[$name]))
        }
    }
}

$sources = [ordered]@{
    provenance = $provenance
    inputs = @(Get-Metadata)
}
$files['sources.json'] = $utf8.GetBytes(($sources | ConvertTo-Json -Depth 8 -Compress))
$manifest = [ordered]@{
    formatVersion = 1
    indexVersion = 0
    id = $id
    version = $Version
    files = @(Get-Metadata)
}
$temp = "$OutputPath.$([Guid]::NewGuid().ToString('N')).tmp"
try {
    $stream = [IO.File]::Open($temp, [IO.FileMode]::CreateNew)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
        try {
            function Write-Entry([string]$name, [byte[]]$bytes) {
                $entry = $archive.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
                $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $entryStream = $entry.Open()
                try { $entryStream.Write($bytes, 0, $bytes.Length) }
                finally { $entryStream.Dispose() }
            }
            Write-Entry 'manifest.json' ($utf8.GetBytes(($manifest | ConvertTo-Json -Depth 8 -Compress)))
            foreach ($name in $files.Keys) { Write-Entry $name $files[$name] }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
    [IO.File]::Move($temp, $OutputPath, $true)
} finally {
    if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
}
Get-Item -LiteralPath $OutputPath
