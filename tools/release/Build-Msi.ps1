#Requires -Version 7.4
[CmdletBinding()]
param(
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version,
    [string]$OutputDirectory,
    [string]$DictionaryDirectory,
    [string]$ReleaseKeyId,
    [string]$ReleasePublicKeyPath,
    [string]$ReleasePrivateKeyPath,
    [switch]$Unsigned,
    [ValidateSet('x64', 'arm64', 'x86')][string]$Architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseTarget.ps1')
$target = Get-ReleaseTarget $Architecture
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$installer = Join-Path $repository 'Installer'
$builder = Join-Path $PSScriptRoot 'Build-MsiPackage.ps1'
$signer = Join-Path $PSScriptRoot 'New-MsiManifest.ps1'
if (-not $DictionaryDirectory) {
    $DictionaryDirectory = Join-Path $repository 'Resources/Dictionaries/base'
}

if ($Unsigned) {
    if ($ReleaseKeyId -or $ReleasePublicKeyPath -or $ReleasePrivateKeyPath) {
        throw 'Unsigned builds cannot specify release signing keys.'
    }
} else {
    $keyDirectory = Join-Path ([Environment]::GetFolderPath('UserProfile')) 'LaywertyReleaseKeys'
    if (-not $ReleaseKeyId) { $ReleaseKeyId = 'laywerty-release' }
    if (-not $ReleasePublicKeyPath) { $ReleasePublicKeyPath = Join-Path $keyDirectory 'public.spki' }
    if (-not $ReleasePrivateKeyPath) { $ReleasePrivateKeyPath = Join-Path $keyDirectory 'private.pem' }
    if ($ReleaseKeyId -cnotmatch '^[A-Za-z0-9_.-]{1,128}$') {
        throw 'Invalid release key identifier.'
    }
    if (!(Test-Path -LiteralPath $ReleasePublicKeyPath -PathType Leaf) -or
        !(Test-Path -LiteralPath $ReleasePrivateKeyPath -PathType Leaf)) {
        throw 'Release signing keys are required. Specify their paths or use -Unsigned for a local test build.'
    }
    $ReleasePublicKeyPath = (Resolve-Path -LiteralPath $ReleasePublicKeyPath).Path
    $ReleasePrivateKeyPath = (Resolve-Path -LiteralPath $ReleasePrivateKeyPath).Path
    $publicKeyBytes = [IO.File]::ReadAllBytes($ReleasePublicKeyPath)
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $key.ImportFromPem([IO.File]::ReadAllText($ReleasePrivateKeyPath))
        if ($key.ExportParameters($true).Curve.Oid.Value -ne '1.2.840.10045.3.1.7' -or
            [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo()) -cne
            [Convert]::ToBase64String($publicKeyBytes)) {
            throw 'Release signing keys must be a matching P-256 key pair.'
        }
    } finally { $key.Dispose() }
}

function Invoke-ReleaseBuild([string]$version, [string]$output) {
    $result = @(& $builder -Version $version -OutputDirectory $output `
        -DictionaryDirectory $DictionaryDirectory -ReleaseKeyId $ReleaseKeyId `
        -ReleasePublicKeyPath $ReleasePublicKeyPath -Architecture $target.Architecture | ForEach-Object {
            if ($_ -is [string]) { Write-Host $_ } else { $_ }
        })[-1]
    if (-not $result.Package -or -not (Test-Path -LiteralPath $result.Package -PathType Leaf)) {
        throw 'The MSI build did not return a package.'
    }
    $result | Add-Member -NotePropertyName Manifest -NotePropertyValue $null
    if (!$Unsigned) {
        $manifestPath = Join-Path $output "Laywerty-$version$($target.Suffix).json"
        $manifestFile = & $signer -Package $result.Package -PrivateKeyPem $ReleasePrivateKeyPath `
            -KeyId $ReleaseKeyId -Origin 'https://github.com/' -OutputPath $manifestPath

        # Проверяем подпись тем же ключом, который передали сборщику MSI.
        $envelope = Get-Content -LiteralPath $manifestFile.FullName -Raw | ConvertFrom-Json
        $payload = [Convert]::FromBase64String($envelope.manifestBase64)
        $manifest = [Text.Encoding]::UTF8.GetString($payload) | ConvertFrom-Json
        $key = [Security.Cryptography.ECDsa]::Create()
        try {
            $read = 0
            $key.ImportSubjectPublicKeyInfo($publicKeyBytes, [ref]$read)
            if ($envelope.keyId -cne $ReleaseKeyId -or $manifest.version -cne $version -or
                $manifest.platform -cne "windows-$($target.Architecture)" -or
                $manifest.minimumWindowsVersion -cne $target.MinimumWindowsVersion -or
                $manifest.sha256 -cne $result.Sha256 -or $manifest.size -ne $result.Size -or
                !$key.VerifyData($payload, [Convert]::FromBase64String($envelope.signature),
                    [Security.Cryptography.HashAlgorithmName]::SHA256,
                    [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)) {
                throw 'The signed manifest does not match the MSI or release public key.'
            }
        } finally { $key.Dispose() }
        $result.Manifest = $manifestFile.FullName
    }
    $result
}

# Явные параметры выпуска сохраняют прежнее поведение и не расходуют локальную нумерацию.
if ($Version -and $OutputDirectory) {
    Invoke-ReleaseBuild $Version $OutputDirectory
    return
}

function Get-NextVersion([version]$current) {
    if ($current.Major -gt 255 -or $current.Minor -gt 255 -or
        $current.Build -lt 0 -or $current.Build -gt 65535 -or $current.Revision -ne -1) {
        throw 'Invalid stored MSI version.'
    }
    if ($current.Build -lt 65535) {
        return [version]::new($current.Major, $current.Minor, $current.Build + 1)
    }
    if ($current.Minor -lt 255) {
        return [version]::new($current.Major, $current.Minor + 1, 0)
    }
    if ($current.Major -lt 255) {
        return [version]::new($current.Major + 1, 0, 0)
    }
    throw 'MSI version range is exhausted.'
}

$bin = Join-Path $installer 'bin'
[void][IO.Directory]::CreateDirectory($bin)
if ((Get-Item -LiteralPath $bin).Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'The installer output directory must be an ordinary directory.'
}

$versionFile = Join-Path $installer 'Version.txt'
$lockPath = Join-Path $bin 'msi-build.lock'
$lock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
$work = $null
$versionTemp = $null
try {
    $lastVersion = [version]::Parse([IO.File]::ReadAllText($versionFile).Trim())
    if (-not $Version) {
        $Version = (Get-NextVersion $lastVersion).ToString()
    }
    $localOutput = -not $OutputDirectory
    if ($localOutput) {
        $packages = Join-Path $bin 'Packages'
        [void][IO.Directory]::CreateDirectory($packages)
        if ((Get-Item -LiteralPath $packages).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'The package directory must be an ordinary directory.'
        }
        $work = Join-Path $bin "msi-work-$([Guid]::NewGuid().ToString('N'))"
        $OutputDirectory = $work
    }

    $result = Invoke-ReleaseBuild $Version $OutputDirectory

    $packageMoved = $false
    $manifestMoved = $false
    $inventoryMoved = $false
    try {
        if ($localOutput) {
            $package = Join-Path $packages (Split-Path -Leaf $result.Package)
            $inventory = Join-Path $packages "msi-inventory$($target.Suffix).json"
            $previousInventory = Join-Path $work 'previous-inventory.json'
            if (Test-Path -LiteralPath $inventory -PathType Leaf) {
                Copy-Item -LiteralPath $inventory -Destination $previousInventory
            }
            [IO.File]::Move($result.Package, $package, $false)
            $packageMoved = $true
            if ($result.Manifest) {
                $manifestPath = Join-Path $packages (Split-Path -Leaf $result.Manifest)
                [IO.File]::Move($result.Manifest, $manifestPath, $false)
                $manifestMoved = $true
                $result.Manifest = $manifestPath
            }
            [IO.File]::Move((Join-Path $work 'msi-inventory.json'), $inventory, $true)
            $inventoryMoved = $true
            $result.Package = $package
        }

        # Номер фиксируется только после успешной сборки, проверки и подписания выпуска.
        if ([version]$Version -gt $lastVersion) {
            $versionTemp = Join-Path $installer ".version-$([Guid]::NewGuid().ToString('N')).tmp"
            [IO.File]::WriteAllText($versionTemp, "$Version`n")
            [IO.File]::Move($versionTemp, $versionFile, $true)
        }
    } catch {
        if ($inventoryMoved) {
            if (Test-Path -LiteralPath $previousInventory -PathType Leaf) {
                [IO.File]::Move($previousInventory, $inventory, $true)
            } else {
                Remove-Item -LiteralPath $inventory -Force
            }
        }
        if ($packageMoved) {
            Remove-Item -LiteralPath $package -Force
        }
        if ($manifestMoved) {
            Remove-Item -LiteralPath $manifestPath -Force
        }
        throw
    }

    if ($localOutput) {
        foreach ($old in Get-ChildItem -LiteralPath $packages -File -Filter 'Laywerty-*') {
            if ($old.FullName -notin @($result.Package, $result.Manifest) -and
                $old.Name -match ('^Laywerty-\d+\.\d+\.\d+' + [regex]::Escape($target.Suffix) + '\.(msi|json)$')) {
                Remove-Item -LiteralPath $old.FullName -Force
            }
        }
    }
    $result
} finally {
    try {
        if ($versionTemp -and (Test-Path -LiteralPath $versionTemp -PathType Leaf)) {
            Remove-Item -LiteralPath $versionTemp -Force
        }
        if ($work -and (Test-Path -LiteralPath $work -PathType Container)) {
            $directory = Get-Item -LiteralPath $work
            if (-not ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                Remove-Item -LiteralPath $work -Recurse -Force
            }
        }
    } finally {
        $lock.Dispose()
    }
}
