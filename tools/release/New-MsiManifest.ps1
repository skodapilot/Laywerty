#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$PrivateKeyPem,
    [Parameter(Mandatory)][string]$KeyId,
    [Parameter(Mandatory)][uri]$Origin,
    [Parameter(Mandatory)][string]$OutputPath,
    [ValidateRange(1, 366)][int]$ValidityDays = 366
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseTarget.ps1')
if (-not $Origin.IsAbsoluteUri -or $Origin.Scheme -cne 'https' -or $Origin.AbsolutePath -ne '/' -or
    $Origin.Query -or $Origin.Fragment -or $Origin.UserInfo -or
    $KeyId.Length -gt 128 -or [string]::IsNullOrWhiteSpace($KeyId)) {
    throw 'An approved HTTPS origin and a bounded key identifier are required.'
}
$file = Get-Item -LiteralPath $Package
if ($file -isnot [IO.FileInfo] -or $file.Length -le 0 -or $file.Length -gt 536870912 -or
    ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
    $file.Name -cnotmatch '^Laywerty-(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-(x64|arm64|x86)\.msi$') {
    throw 'Expected a bounded, versioned Laywerty MSI.'
}
$versionText = "$($Matches[1]).$($Matches[2]).$($Matches[3])"
$target = Get-ReleaseTarget $Matches[4]
$version = [version]$versionText
if ($version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -gt 65535) {
    throw 'Invalid Windows Installer version.'
}
$build = ($version.Major * 256L + $version.Minor) * 65536L + $version.Build
if ($build -le 0) { throw 'A nonzero installer version is required.' }
$stream = [IO.FileStream]::new($file.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    # Версия и идентичность продукта проверяются по таблицам самого MSI.
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $method = [Reflection.BindingFlags]::InvokeMethod
    $property = [Reflection.BindingFlags]::GetProperty
    $db = $installer.GetType().InvokeMember('OpenDatabase', $method, $null, $installer, @($file.FullName, 0))
    try {
        $summary = $db.GetType().InvokeMember('SummaryInformation', $property, $null, $db, @(0))
        try {
            $template = $summary.GetType().InvokeMember('Property', $property, $null, $summary, @(7))
            $wordCount = [int]$summary.GetType().InvokeMember('Property', $property, $null, $summary, @(15))
            if (!$template.StartsWith($target.MsiTemplate, [StringComparison]::Ordinal) -or ($wordCount -band 8) -eq 0) {
                throw 'MSI must declare its release architecture and unelevated installation.'
            }
        } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary) }
        $view = $db.GetType().InvokeMember('OpenView', $method, $null, $db, @('SELECT `Property`, `Value` FROM `Property`'))
        try {
            $null = $view.GetType().InvokeMember('Execute', $method, $null, $view, $null)
            $fields = @{}
            while ($record = $view.GetType().InvokeMember('Fetch', $method, $null, $view, $null)) {
                try {
                    $name = $record.GetType().InvokeMember('StringData', $property, $null, $record, 1)
                    $fields[$name] = $record.GetType().InvokeMember('StringData', $property, $null, $record, 2)
                } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record) }
            }
        } finally {
            $null = $view.GetType().InvokeMember('Close', $method, $null, $view, $null)
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
        }
        if ($fields.ProductName -cne 'Laywerty' -or $fields.ProductVersion -cne $versionText -or
            $fields.UpgradeCode -ne '{E65E94ED-BC8F-41D8-BB26-0F3A810E95E5}' -or
            [Guid]$fields.ProductCode -ne (Get-ReleaseProductCode $versionText $target) -or
            $fields.ALLUSERS) {
            throw 'MSI identity does not match the Laywerty release.'
        }
    } finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($db)
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    }
    $now = [DateTimeOffset]::UtcNow
    $payload = [Text.Encoding]::UTF8.GetBytes(([ordered]@{
        schemaVersion = 2
        product = 'Laywerty'
        platform = "windows-$($target.Architecture)"
        channel = 'stable'
        packageFormat = 'msi'
        build = $build
        version = $versionText
        minimumWindowsVersion = $target.MinimumWindowsVersion
        publishedAt = $now.ToString("yyyy-MM-ddTHH:mm:ss'Z'")
        validUntil = $now.AddDays($ValidityDays).ToString("yyyy-MM-ddTHH:mm:ss'Z'")
        packageUri = [uri]::new($Origin, "/skodapilot/Laywerty/releases/download/v$versionText/$($file.Name)").AbsoluteUri
        size = $stream.Length
        sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
    } | ConvertTo-Json -Compress))
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $key.ImportFromPem([IO.File]::ReadAllText((Resolve-Path -LiteralPath $PrivateKeyPem).Path))
        if ($key.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') {
            throw 'The release key must use P-256.'
        }
        $signature = $key.SignData($payload, [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
    } finally { $key.Dispose() }
    $envelope = [ordered]@{
        keyId = $KeyId
        manifestBase64 = [Convert]::ToBase64String($payload)
        signature = [Convert]::ToBase64String($signature)
    } | ConvertTo-Json -Compress
    $output = [IO.FileStream]::new([IO.Path]::GetFullPath($OutputPath), [IO.FileMode]::CreateNew,
        [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $output.Write([Text.Encoding]::UTF8.GetBytes($envelope))
        $output.Flush($true)
    } finally { $output.Dispose() }
    Get-Item -LiteralPath $OutputPath
} finally { $stream.Dispose() }
