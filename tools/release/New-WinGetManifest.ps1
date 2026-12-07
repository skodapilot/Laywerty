#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Package,
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseTarget.ps1')

function Read-Installer([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    if ($file -isnot [IO.FileInfo] -or $file.Name -cnotmatch '^Laywerty-(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-(x64|arm64|x86)\.msi$') {
        throw 'Expected a versioned Laywerty MSI.'
    }
    $version = "$($Matches[1]).$($Matches[2]).$($Matches[3])"
    $target = Get-ReleaseTarget $Matches[4]
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $method = [Reflection.BindingFlags]::InvokeMethod
    $property = [Reflection.BindingFlags]::GetProperty
    $database = $null
    try {
        $database = $installer.GetType().InvokeMember('OpenDatabase', $method, $null, $installer, @($file.FullName, 0))
        $summary = $database.GetType().InvokeMember('SummaryInformation', $property, $null, $database, @(0))
        try {
            $template = $summary.GetType().InvokeMember('Property', $property, $null, $summary, @(7))
            $wordCount = [int]$summary.GetType().InvokeMember('Property', $property, $null, $summary, @(15))
            if (!$template.StartsWith($target.MsiTemplate, [StringComparison]::Ordinal) -or ($wordCount -band 8) -eq 0) {
                throw 'MSI architecture or installation scope does not match.'
            }
        } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary) }
        $view = $database.GetType().InvokeMember('OpenView', $method, $null, $database, @('SELECT `Property`, `Value` FROM `Property`'))
        try {
            $null = $view.GetType().InvokeMember('Execute', $method, $null, $view, $null)
            $fields = @{}
            while ($record = $view.GetType().InvokeMember('Fetch', $method, $null, $view, $null)) {
                try {
                    $name = $record.GetType().InvokeMember('StringData', $property, $null, $record, 1)
                    $fields[$name] = $record.GetType().InvokeMember('StringData', $property, $null, $record, 2)
                } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record) }
            }
        } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
        if ($fields.ProductName -cne 'Laywerty' -or $fields.ProductVersion -cne $version -or
            $fields.UpgradeCode -ne '{E65E94ED-BC8F-41D8-BB26-0F3A810E95E5}' -or
            [Guid]$fields.ProductCode -ne (Get-ReleaseProductCode $version $target) -or $fields.ALLUSERS) {
            throw 'MSI product identity or installation scope does not match.'
        }
        [pscustomobject]@{
            Version = $version
            Architecture = $target.Architecture
            MinimumOSVersion = "$($target.MinimumWindowsVersion).0"
            Url = "https://github.com/skodapilot/Laywerty/releases/download/v$version/$($file.Name)"
            Hash = $hash
            ProductCode = ([Guid]$fields.ProductCode).ToString('B').ToUpperInvariant()
            UpgradeCode = ([Guid]$fields.UpgradeCode).ToString('B').ToUpperInvariant()
        }
    } finally {
        if ($database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    }
}

$installers = @($Package | ForEach-Object { Read-Installer $_ })
if ($installers.Count -eq 0 -or @($installers.Version | Select-Object -Unique).Count -ne 1 -or
    @($installers.Architecture | Select-Object -Unique).Count -ne $installers.Count) {
    throw 'Supply one version and at most one MSI per architecture.'
}
$version = $installers[0].Version
$packageId = 'osoTEC.Laywerty'
$destination = Join-Path $OutputDirectory "manifests/o/osoTEC/Laywerty/$version"
if (Test-Path -LiteralPath $destination) { throw 'Manifest directory already exists.' }
New-Item -ItemType Directory -Path $destination | Out-Null

@"
PackageIdentifier: $packageId
PackageVersion: $version
DefaultLocale: ru-RU
ManifestType: version
ManifestVersion: 1.6.0
"@ | Set-Content -LiteralPath (Join-Path $destination "$packageId.yaml") -Encoding utf8

$installerEntries = foreach ($entry in $installers) {
    @"
- Architecture: $($entry.Architecture)
  MinimumOSVersion: $($entry.MinimumOSVersion)
  InstallerUrl: $($entry.Url)
  InstallerSha256: $($entry.Hash)
  ProductCode: '$($entry.ProductCode)'
  AppsAndFeaturesEntries:
  - DisplayName: Laywerty
    Publisher: Laywerty
    ProductCode: '$($entry.ProductCode)'
    UpgradeCode: '$($entry.UpgradeCode)'
"@
}

@"
PackageIdentifier: $packageId
PackageVersion: $version
InstallerLocale: ru-RU
InstallerType: wix
Scope: user
InstallModes:
- interactive
- silent
- silentWithProgress
Installers:
$($installerEntries -join "`n")
ManifestType: installer
ManifestVersion: 1.6.0
"@ | Set-Content -LiteralPath (Join-Path $destination "$packageId.installer.yaml") -Encoding utf8

@"
PackageIdentifier: $packageId
PackageVersion: $version
PackageLocale: ru-RU
Publisher: Laywerty
PublisherUrl: https://github.com/skodapilot/Laywerty
PackageName: Laywerty
PackageUrl: https://github.com/skodapilot/Laywerty
License: MIT
LicenseUrl: https://github.com/skodapilot/Laywerty/blob/v$version/LICENSE.txt
ShortDescription: Автоматический переключатель русской и английской раскладок.
ManifestType: defaultLocale
ManifestVersion: 1.6.0
"@ | Set-Content -LiteralPath (Join-Path $destination "$packageId.locale.ru-RU.yaml") -Encoding utf8

Get-Item -LiteralPath $destination
