#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$ReleaseKeyId,
    [string]$ReleasePublicKey,
    [string]$DictionaryDirectory,
    [ValidateSet('x64', 'arm64', 'x86')][string]$Architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseTarget.ps1')
$target = Get-ReleaseTarget $Architecture
$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (-not $DictionaryDirectory) {
    $DictionaryDirectory = Join-Path $repository 'Resources/Dictionaries/base'
}
if (-not [OperatingSystem]::IsWindows() -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -notin @('X64', 'Arm64', 'X86')) {
    throw 'This release workflow requires Windows x64, ARM64 or x86.'
}
if (-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $OutputDirectory -notmatch '^[A-Za-z]:[\\/]') {
    throw 'Choose a new absolute local output directory.'
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($output)).DriveType -ne [IO.DriveType]::Fixed) {
    throw 'Choose a fixed local drive for the release output.'
}
if (Test-Path -LiteralPath $output) {
    throw 'Choose a new output directory; existing content is never overwritten.'
}
$parent = Get-Item -LiteralPath ([IO.Path]::GetDirectoryName($output))
while ($null -ne $parent) {
    if ($parent -isnot [IO.DirectoryInfo] -or ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The output directory must have ordinary local directory ancestors.'
    }
    $parent = $parent.Parent
}
New-Item -ItemType Directory -Path $output | Out-Null
$publish = Join-Path $output 'publish'
if ([bool]$ReleaseKeyId -ne [bool]$ReleasePublicKey) {
    throw 'Both release trust inputs must be supplied together.'
}

# Каждый выпуск получает пакеты непосредственно из исходных словарей, независимо от локальных сборок.
$packDirectory = Join-Path $output 'dictionary-packs'
New-Item -ItemType Directory -Path $packDirectory | Out-Null
$generator = Join-Path $repository 'tools/dictionaries/New-DictionaryPack.ps1'
& $generator -Kind Base -DictionaryDirectory $DictionaryDirectory `
    -OutputPath (Join-Path $packDirectory 'base.lwdpack') | Out-Null
& $generator -Kind Technical -DictionaryDirectory (Join-Path $repository 'Resources/Dictionaries') `
    -OutputPath (Join-Path $packDirectory 'technical.lwdpack') | Out-Null

$assemblyVersion = "$Version.0"
# CLR резервирует 65535 в AssemblyVersion; точная версия выпуска остаётся в FileVersion.
if (([version]$Version).Build -eq 65535) {
    $parsed = [version]$Version
    $assemblyVersion = "$($parsed.Major).$($parsed.Minor).65534.0"
}
# PowerShell должен декодировать перенаправленный вывод dotnet как UTF-8.
$previousOutputEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    dotnet publish (Join-Path $repository 'src/Laywerty') `
        -c Release -r "win-$($target.Architecture)" --self-contained true -o $publish `
        "-p:Version=$Version" "-p:AssemblyVersion=$assemblyVersion" "-p:FileVersion=$Version.0" -p:DebugType=None -p:DebugSymbols=false `
        "-p:LaywertyReleaseKeyId=$ReleaseKeyId" "-p:LaywertyReleasePublicKey=$ReleasePublicKey" `
        -p:SkipBaseDictionaryPack=true -p:SkipTechnicalDictionaryPack=true | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "Windows publish failed with exit code $LASTEXITCODE."
    }
} finally {
    [Console]::OutputEncoding = $previousOutputEncoding
}

$publishedDictionaries = Join-Path $publish 'Dictionaries'
New-Item -ItemType Directory -Path $publishedDictionaries -Force | Out-Null
foreach ($name in @('base.lwdpack', 'technical.lwdpack')) {
    Copy-Item -LiteralPath (Join-Path $packDirectory $name) -Destination $publishedDictionaries
}

# Публикация содержит только целевую полезную нагрузку и лицензии.
# Отдельные исходные словарные файлы не попадают в дерево публикации: только созданные пакеты.
$files = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
$unique = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$expanded = 0L
$licenses = @('LICENSE.txt', 'license/QwertySwitcher/LICENSE.txt', 'license/Inter/LICENSE.txt', 'license/Interop.UIAutomationClient/LICENSE.txt', 'license/Lucide/LICENSE.txt')
$dictionaryPacks = @('Dictionaries/base.lwdpack', 'Dictionaries/technical.lwdpack')
$spelling = @(
    'Spelling/ru_RU.dic', 'Spelling/ru_RU.aff', 'Spelling/en_US.dic', 'Spelling/en_US.aff',
    'Spelling/en_GB.dic', 'Spelling/en_GB.aff', 'Spelling/ru-100k.txt', 'Spelling/en-80k.txt',
    'Spelling/hunspell-ru-license.txt', 'Spelling/hunspell-en-us-license.txt',
    'Spelling/hunspell-en-gb-license.txt', 'Spelling/symspell-license.txt',
    'Spelling/wecantspell-license.txt', 'Spelling/MPL-1.1.txt', 'Spelling/CC-BY-3.0.txt',
    'Spelling/LGPL-2.1.txt', 'Spelling/LGPL-3.0.txt', 'Spelling/GPL-3.0.txt',
    'Spelling/spelling-dictionary-provenance.md', 'SymSpell.dll', 'WeCantSpell.Hunspell.dll'
)
foreach ($item in Get-ChildItem -LiteralPath $publish -Recurse -Force) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'The publish output contains a nonordinary entry.'
    }
    $relative = [IO.Path]::GetRelativePath($publish, $item.FullName).Replace('\', '/')
    if ($item.PSIsContainer) {
        if ($relative -cnotin @('ru', 'license', 'license/QwertySwitcher', 'license/Inter', 'license/Interop.UIAutomationClient', 'license/Lucide', 'Spelling', 'Dictionaries')) {
            throw "Unexpected publish directory: $relative"
        }
        continue
    }
    if ($relative -match '^[A-Za-z0-9_.-]+\.pdb$') {
        continue
    }
    if ($relative -cnotin ($licenses + $spelling + $dictionaryPacks) -and $relative -cnotmatch '^([A-Za-z0-9_.-]+\.dll|ru/[A-Za-z0-9_.-]+\.resources\.dll|createdump\.exe|Laywerty\.(exe|deps\.json|runtimeconfig\.json))$') {
        throw "Unexpected publish file: $relative"
    }
    if (-not $unique.Add($relative) -or $relative.Length -gt 200 -or $item.Length -gt 268435456) {
        throw 'The publish file is ambiguous or exceeds package bounds.'
    }
    $expanded += $item.Length
    $files.Add($relative, $item.FullName)
}
$native = @(
    'Laywerty.exe', 'hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll',
    'av_libglesv2.dll', 'libHarfBuzzSharp.dll', 'libSkiaSharp.dll'
)
$required = @(
    'Laywerty.dll',
    'Laywerty.deps.json', 'Laywerty.runtimeconfig.json',
    'Laywerty.Core.dll', 'Interop.UIAutomationClient.dll'
) + $native
foreach ($name in ($required + $licenses + $spelling + $dictionaryPacks)) {
    if (-not $files.ContainsKey($name)) { throw "Required publish file is missing: $name" }
}
foreach ($name in $native) {
    if ((Read-PeMachine $files[$name]) -ne $target.Machine) {
        throw "Incorrect native architecture: $name"
    }
}
$names = [string[]]@($files.Keys)
[Array]::Sort($names, [StringComparer]::Ordinal)
if ($files.Count -gt 512 -or $expanded -gt 1073741824) {
    throw 'The publish inventory exceeds package bounds.'
}
[pscustomobject]@{
    PublishDirectory = $publish
    Files = $names
    Version = $Version
}
