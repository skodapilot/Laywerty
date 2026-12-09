#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MsiPath,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$PublishDirectory,
    [Parameter(Mandatory)][string[]]$ExpectedFiles,
    [ValidateSet('x64', 'arm64', 'x86')][string]$Architecture = 'x64'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseTarget.ps1')
$target = Get-ReleaseTarget $Architecture
$msiPath = (Resolve-Path -LiteralPath $MsiPath).Path
$installer = New-Object -ComObject WindowsInstaller.Installer
$method = [Reflection.BindingFlags]::InvokeMethod
$property = [Reflection.BindingFlags]::GetProperty
$database = $installer.GetType().InvokeMember('OpenDatabase', $method, $null, $installer, @($msiPath, 0))

# Читаем физические таблицы MSI; установщик при этом не запускается.
function Read-Rows([string]$sql, [int]$fields) {
    $view = $database.GetType().InvokeMember('OpenView', $method, $null, $database, @($sql))
    try {
        $null = $view.GetType().InvokeMember('Execute', $method, $null, $view, $null)
        while ($record = $view.GetType().InvokeMember('Fetch', $method, $null, $view, $null)) {
            try {
                $values = [string[]]::new($fields)
                for ($i = 0; $i -lt $fields; $i++) {
                    $values[$i] = $record.GetType().InvokeMember('StringData', $property, $null, $record, $i + 1)
                }
                [pscustomobject]@{ Fields = $values }
            } finally {
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record)
            }
        }
    } finally {
        $null = $view.GetType().InvokeMember('Close', $method, $null, $view, $null)
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
    }
}

function Get-LongName([string]$value) {
    (($value -split ':', 2)[0] -split '\|')[-1]
}

try {
    $summary = $database.GetType().InvokeMember('SummaryInformation', $property, $null, $database, @(0))
    try {
        $template = $summary.GetType().InvokeMember('Property', $property, $null, $summary, @(7))
        $wordCount = [int]$summary.GetType().InvokeMember('Property', $property, $null, $summary, @(15))
        if (!$template.StartsWith($target.MsiTemplate, [StringComparison]::Ordinal) -or ($wordCount -band 8) -eq 0) {
            throw 'MSI summary does not declare the requested architecture and an unelevated package.'
        }
    } finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary)
    }
    $properties = @{}
    foreach ($row in Read-Rows 'SELECT `Property`, `Value` FROM `Property`' 2) {
        $properties[$row.Fields[0]] = $row.Fields[1]
    }
    $expectedProductCode = Get-ReleaseProductCode $Version $target
    if ($properties.ProductName -cne 'Laywerty' -or $properties.ProductVersion -cne $Version -or
        $properties.UpgradeCode -ne '{E65E94ED-BC8F-41D8-BB26-0F3A810E95E5}' -or
        [Guid]$properties.ProductCode -ne $expectedProductCode -or
        $properties.ALLUSERS -or $properties.ProductLanguage -ne '1049') {
        throw 'MSI product identity or installation scope does not match.'
    }
    $minimumBuild = ([version]$target.MinimumWindowsVersion).Build
    $conditions = @(Read-Rows 'SELECT `Condition` FROM `LaunchCondition`' 1 | ForEach-Object { $_.Fields[0] })
    if ($conditions -cnotcontains "Installed OR WINDOWSBUILDNUMBER >= $minimumBuild") {
        throw 'MSI minimum Windows version does not match the release target.'
    }
    if ($conditions -cnotcontains 'Installed OR NOT LAYWERTY_SAME_VERSION') {
        throw 'MSI must prevent two architectures of the same version from sharing the installation directory.'
    }
    $buildSearch = @(Read-Rows 'SELECT `Type` FROM `RegLocator` WHERE `Signature_` = ''WindowsBuildNumberSearch''' 1)
    if ($buildSearch.Count -ne 1 -or
        (([int]$buildSearch[0].Fields[0] -band 16) -ne 0) -ne ($target.Architecture -ne 'x86')) {
        throw 'MSI Windows build lookup uses the wrong registry view.'
    }
    $exitControls = @{}
    foreach ($row in Read-Rows 'SELECT `Control`, `X`, `Y`, `Width`, `Height` FROM `Control` WHERE `Dialog_` = ''ExitDialog''' 5) {
        $exitControls[$row.Fields[0]] = $row.Fields
    }
    $checkbox = $exitControls.OptionalCheckBox
    $bitmap = $exitControls.Bitmap
    if (!$checkbox -or !$bitmap -or
        $checkbox[1] -ne '135' -or $checkbox[2] -ne '190' -or
        ([int]$bitmap[1] + [int]$bitmap[3]) -gt [int]$checkbox[1] -or
        $properties.WIXUI_EXITDIALOGOPTIONALCHECKBOX -ne '1') {
        throw 'The launch checkbox must be checked by default and remain in its original position outside the artwork.'
    }
    $licenseControls = @{}
    foreach ($row in Read-Rows 'SELECT `Control`, `X`, `Y`, `Width` FROM `Control` WHERE `Dialog_` = ''WelcomeEulaDlg''' 4) {
        $licenseControls[$row.Fields[0]] = $row.Fields
    }
    $licenseCheckbox = $licenseControls.LicenseAcceptedCheckBox
    $licenseBitmap = $licenseControls.Bitmap
    if (!$licenseCheckbox -or !$licenseBitmap -or
        $licenseCheckbox[1] -ne '130' -or $licenseCheckbox[2] -ne '207' -or
        ([int]$licenseBitmap[1] + [int]$licenseBitmap[3]) -gt [int]$licenseCheckbox[1]) {
        throw 'The license checkbox must remain in its original position outside the artwork.'
    }
    $directories = @{}
    foreach ($row in Read-Rows 'SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`' 3) {
        $directories[$row.Fields[0]] = $row.Fields
    }
    if ($directories.INSTALLFOLDER[1] -ne 'UserPrograms' -or
        (Get-LongName $directories.INSTALLFOLDER[2]) -cne 'Laywerty' -or
        $directories.UserPrograms[1] -ne 'LocalAppDataFolder' -or
        (Get-LongName $directories.UserPrograms[2]) -cne 'Programs') {
        throw 'The MSI installation directory is not the per-user Programs directory.'
    }
    $components = @{}
    foreach ($row in Read-Rows 'SELECT `Component`, `ComponentId`, `Directory_`, `Attributes`, `KeyPath` FROM `Component`' 5) {
        if ((([int]$row.Fields[3] -band 256) -ne 0) -ne ($target.Architecture -ne 'x86')) {
            throw 'MSI component bitness does not match the release target.'
        }
        $components[$row.Fields[0]] = $row.Fields
    }
    $registry = @{}
    foreach ($row in Read-Rows 'SELECT `Registry`, `Root`, `Key` FROM `Registry`' 3) {
        $registry[$row.Fields[0]] = $row.Fields
        if ($row.Fields[1] -ne '1' -or -not $row.Fields[2].StartsWith('Software\Laywerty\Installer')) {
            throw 'Unexpected MSI registry ownership.'
        }
    }
    $actual = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $identities = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($row in Read-Rows 'SELECT `File`, `Component_`, `FileName`, `FileSize` FROM `File`' 4) {
        $component = $components[$row.Fields[1]]
        if (-not $component -or ([int]$component[3] -band 4) -eq 0 -or
            -not $registry.ContainsKey($component[4])) {
            throw 'A per-user file component has no owned registry key path.'
        }
        $path = Get-LongName $row.Fields[2]
        $directory = $component[2]
        while ($directory -ne 'INSTALLFOLDER') {
            if (-not $directories.ContainsKey($directory)) { throw 'File escapes the installation directory.' }
            $path = (Get-LongName $directories[$directory][2]) + '/' + $path
            $directory = $directories[$directory][1]
        }
        if (-not $actual.Add($path)) { throw "Duplicate installer file: $path" }
        $source = Get-Item -LiteralPath (Join-Path $PublishDirectory $path)
        if ($source.Length -ne [long]$row.Fields[3]) { throw "Incorrect installer file size: $path" }
        $identities.Add($path, $component[1])
    }
    if (-not $actual.SetEquals($ExpectedFiles)) { throw 'MSI files differ from the validated publish inventory.' }
    foreach ($name in @('Laywerty.exe', 'Dictionaries/base.lwdpack', 'Dictionaries/technical.lwdpack')) {
        if (-not $actual.Contains($name)) { throw "Required MSI file missing: $name" }
    }
    $actions = @{}
    foreach ($row in Read-Rows 'SELECT `Action`, `Sequence` FROM `InstallExecuteSequence`' 2) {
        $actions[$row.Fields[0]] = [int]$row.Fields[1]
    }
    if ($actions.RemoveExistingProducts -le $actions.InstallInitialize -or
        $actions.RemoveExistingProducts -ge $actions.InstallFinalize) {
        throw 'Major upgrade is not inside the MSI transaction.'
    }
    [pscustomobject]@{
        ProductCode = $properties.ProductCode
        UpgradeCode = $properties.UpgradeCode
        Version = $properties.ProductVersion
        Files = $actual.Count
        Components = $identities
    }
} finally {
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database)
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
}
