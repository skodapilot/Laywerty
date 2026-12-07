function Get-ReleaseTarget([string]$Architecture) {
    switch ($Architecture) {
        'x64' {
            [pscustomobject]@{
                Architecture = 'x64'
                Suffix = '-x64'
                MsiTemplate = 'x64;'
                MinimumWindowsVersion = '10.0.19044'
                Machine = 0x8664
            }
        }
        'arm64' {
            [pscustomobject]@{
                Architecture = 'arm64'
                Suffix = '-arm64'
                MsiTemplate = 'Arm64;'
                MinimumWindowsVersion = '10.0.22621'
                Machine = 0xAA64
            }
        }
        'x86' {
            [pscustomobject]@{
                Architecture = 'x86'
                Suffix = '-x86'
                MsiTemplate = 'Intel;'
                MinimumWindowsVersion = '10.0.19044'
                Machine = 0x014C
            }
        }
        default { throw "Unsupported release architecture: $Architecture" }
    }
}

function Get-ReleaseProductCode([string]$Version, $Target) {
    $identity = "laywerty/product/$Version$($Target.Suffix)"
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes($identity))).Substring(0, 32)
    [Guid]::ParseExact($hash, 'N')
}

function Read-PeMachine([string]$Path) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw "Not a PE file: $Path" }
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE header: $Path" }
        $reader.ReadUInt16()
    } finally { $reader.Dispose() }
}
