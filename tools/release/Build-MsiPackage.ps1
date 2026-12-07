#Requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Version,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$DictionaryDirectory,
    [string]$ReleaseKeyId,
    [string]$ReleasePublicKeyPath,
    [ValidateSet('x64', 'arm64', 'x86')][string]$Architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseTarget.ps1')
$target = Get-ReleaseTarget $Architecture
$releaseVersion = [version]$Version
if ($releaseVersion.Major -gt 255 -or $releaseVersion.Minor -gt 255 -or $releaseVersion.Build -gt 65535) {
    throw 'Version exceeds Windows Installer limits (255.255.65535).'
}
$build = ($releaseVersion.Major * 256L + $releaseVersion.Minor) * 65536L + $releaseVersion.Build
if ($build -le 0) { throw 'A nonzero installer version is required.' }

$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if ([bool]$ReleaseKeyId -ne [bool]$ReleasePublicKeyPath) { throw 'Both release trust inputs are required.' }
$publicKey = ''
if ($ReleasePublicKeyPath) {
    if ($ReleaseKeyId -cnotmatch '^[A-Za-z0-9_.-]{1,128}$') { throw 'Invalid release key identifier.' }
    $bytes = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ReleasePublicKeyPath).Path)
    $key = [Security.Cryptography.ECDsa]::Create()
    try {
        $read = 0
        $key.ImportSubjectPublicKeyInfo($bytes, [ref]$read)
        if ($read -ne $bytes.Length -or $key.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') {
            throw 'Release public key must use P-256.'
        }
        $publicKey = [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
    } finally { $key.Dispose() }
}
# Публикация генерирует оба пакета из исходных словарей и проверяет полный инвентарь.
$publishResult = & (Join-Path $PSScriptRoot 'Publish-Windows.ps1') `
    -Version $Version -OutputDirectory $OutputDirectory `
    -DictionaryDirectory $DictionaryDirectory -ReleaseKeyId $ReleaseKeyId -ReleasePublicKey $publicKey `
    -Architecture $target.Architecture
$inventory = @($publishResult | Where-Object { $_ -isnot [string] })[-1]
$publish = $inventory.PublishDirectory
if (-not $publish) { throw 'Publish inventory was not returned.' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$names = [string[]]$inventory.Files
[Array]::Sort($names, [StringComparer]::Ordinal)

# Реестр HKCU служит ключевым путём компонентов установки в профиль пользователя.
# Идентификаторы выводятся из относительных путей, поэтому остаются стабильными между выпусками.
$namespace = 'http://wixtoolset.org/schemas/v4/wxs'
function Get-PathId([string]$relative) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
        [Text.Encoding]::UTF8.GetBytes($relative.ToLowerInvariant()))).Substring(0, 32)
}
function Get-ComponentGuid([string]$name) {
    [Guid]::ParseExact((Get-PathId "Laywerty/component/$($target.Architecture)/$name"), 'N').ToString()
}
$fragmentPath = Join-Path $output 'Payload.generated.wxs'
$settings = [Xml.XmlWriterSettings]::new()
$settings.Indent = $true
$writer = [Xml.XmlWriter]::Create($fragmentPath, $settings)
try {
    $writer.WriteStartElement('Wix', $namespace)
    $writer.WriteStartElement('Fragment', $namespace)
    $writer.WriteStartElement('DirectoryRef', $namespace)
    $writer.WriteAttributeString('Id', 'INSTALLFOLDER')
    $directories = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in $names) {
        $relative = [IO.Path]::GetDirectoryName($name).Replace('\', '/')
        while ($relative) {
            [void]$directories.Add($relative)
            $relative = [IO.Path]::GetDirectoryName($relative).Replace('\', '/')
        }
    }
    function Write-Directory([string]$relative) {
        foreach ($child in $directories | Sort-Object) {
            if ([IO.Path]::GetDirectoryName($child).Replace('\', '/') -ne $relative) { continue }
            $writer.WriteStartElement('Directory', $namespace)
            $writer.WriteAttributeString('Id', 'Dir' + (Get-PathId $child))
            $writer.WriteAttributeString('Name', [IO.Path]::GetFileName($child))
            Write-Directory $child
            $writer.WriteEndElement()
        }
    }
    Write-Directory ''
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $writer.WriteStartElement('Fragment', $namespace)
    $writer.WriteStartElement('ComponentGroup', $namespace)
    $writer.WriteAttributeString('Id', 'ApplicationPayload')
    $removeFolders = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($name in $names) {
        $id = Get-PathId $name
        $relative = [IO.Path]::GetDirectoryName($name).Replace('\', '/')
        $directoryId = if ($relative) { 'Dir' + (Get-PathId $relative) } else { 'INSTALLFOLDER' }
        $writer.WriteStartElement('Component', $namespace)
        $writer.WriteAttributeString('Id', 'Component' + $id)
        $writer.WriteAttributeString('Guid', (Get-ComponentGuid $name))
        $writer.WriteAttributeString('Directory', $directoryId)
        $writer.WriteStartElement('File', $namespace)
        $writer.WriteAttributeString('Id', 'File' + $id)
        $writer.WriteAttributeString('Source', (Join-Path $publish $name))
        $writer.WriteEndElement()
        $writer.WriteStartElement('RegistryValue', $namespace)
        $writer.WriteAttributeString('Root', 'HKCU')
        $writer.WriteAttributeString('Key', 'Software\Laywerty\Installer\Components')
        $writer.WriteAttributeString('Name', $id)
        $writer.WriteAttributeString('Type', 'integer')
        $writer.WriteAttributeString('Value', '1')
        $writer.WriteAttributeString('KeyPath', 'yes')
        $writer.WriteEndElement()
        while ($relative -and $removeFolders.Add($relative)) {
            $folderId = Get-PathId $relative
            $writer.WriteStartElement('RemoveFolder', $namespace)
            $writer.WriteAttributeString('Id', 'Remove' + $folderId)
            $writer.WriteAttributeString('Directory', 'Dir' + $folderId)
            $writer.WriteAttributeString('On', 'uninstall')
            $writer.WriteEndElement()
            $relative = [IO.Path]::GetDirectoryName($relative).Replace('\', '/')
        }
        $writer.WriteEndElement()
    }
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $writer.WriteEndElement()
} finally {
    $writer.Dispose()
}

$licenseRtf = Join-Path $output 'License.rtf'
$license = [IO.File]::ReadAllText((Join-Path $publish 'LICENSE.txt'))
$rtf = $license.Replace('\', '\\').Replace('{', '\{').Replace('}', '\}')
$rtf = $rtf.Replace("`r`n", "`n").Replace("`n", '\par ')
[IO.File]::WriteAllText($licenseRtf, "{\rtf1\ansi $rtf}", [Text.Encoding]::ASCII)

# Фоновое изображение оставляет белой область текста и кнопок стандартных диалогов WiX.
Add-Type -AssemblyName System.Drawing.Common
$logo = [System.Drawing.Image]::FromFile((Join-Path $repository 'src/Laywerty/Assets/LayWerty.png'))
function Write-InstallerArtwork([string]$path, [int]$width, [int]$height,
    [System.Drawing.Rectangle]$logoBounds, [int]$panelWidth) {
    $bitmap = [System.Drawing.Bitmap]::new($width, $height, [System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::White)
        if ($panelWidth -gt 0) {
            $brush = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(241, 246, 252))
            try { $graphics.FillRectangle($brush, 0, 0, $panelWidth, $height) }
            finally { $brush.Dispose() }
        }
        $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $graphics.DrawImage($logo, $logoBounds)
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}
$dialogImage = Join-Path $output 'Dialog.png'
$dialogPanelImage = Join-Path $output 'DialogPanel.png'
$bannerImage = Join-Path $output 'Banner.png'
try {
    Write-InstallerArtwork $dialogImage 493 312 ([System.Drawing.Rectangle]::new(8, 82, 148, 148)) 165
    Write-InstallerArtwork $dialogPanelImage 165 312 ([System.Drawing.Rectangle]::new(8, 82, 148, 148)) 165
    Write-InstallerArtwork $bannerImage 493 58 ([System.Drawing.Rectangle]::new(433, 3, 52, 52)) 0
} finally {
    $logo.Dispose()
}

# PowerShell должен декодировать перенаправленный вывод dotnet как UTF-8.
$previousOutputEncoding = [Console]::OutputEncoding
try {
    [Console]::OutputEncoding = [Text.Encoding]::UTF8
    dotnet build (Join-Path $repository 'Installer/Laywerty.wixproj') -c Release `
        "-p:ProductVersion=$Version" "-p:ProductCode=$(Get-ReleaseProductCode $Version $target)" `
        "-p:InstallerPlatform=$($target.Architecture)" "-p:MinimumWindowsBuild=$(([version]$target.MinimumWindowsVersion).Build)" `
        "-p:ShortcutComponentGuid=$(Get-ComponentGuid '@StartMenuShortcut')" `
        "-p:RegistrationComponentGuid=$(Get-ComponentGuid '@InstallationRegistration')" `
        "-p:PayloadFragment=$fragmentPath" `
        "-p:LicenseRtf=$licenseRtf" `
        "-p:ProductExeFileId=File$(Get-PathId 'Laywerty.exe')" `
        "-p:DialogImage=$dialogImage" "-p:DialogPanelImage=$dialogPanelImage" "-p:BannerImage=$bannerImage" `
        "-p:OutputPath=$output\msi\" "-p:BaseIntermediateOutputPath=$output\wix-obj\"
    if ($LASTEXITCODE -ne 0) { throw "WiX build failed with exit code $LASTEXITCODE." }
} finally {
    [Console]::OutputEncoding = $previousOutputEncoding
}
$msi = (Resolve-Path -LiteralPath (Join-Path $output 'msi/Laywerty.msi')).Path
# Стандартные флажки WiX имеют непрозрачный системный фон.
# Оставляем изображение только слева в обоих диалогах с флажками.
$installer = New-Object -ComObject WindowsInstaller.Installer
$method = [Reflection.BindingFlags]::InvokeMethod
try {
    $database = $installer.GetType().InvokeMember('OpenDatabase', $method, $null, $installer, @($msi, 1))
    try {
        $sql = 'UPDATE `Control` SET `Width` = 124, `Text` = ''DialogPanelImage'' WHERE `Control` = ''Bitmap'' AND (`Dialog_` = ''WelcomeEulaDlg'' OR `Dialog_` = ''ExitDialog'')'
        $view = $database.GetType().InvokeMember('OpenView', $method, $null, $database, @($sql))
        try {
            $null = $view.GetType().InvokeMember('Execute', $method, $null, $view, $null)
        } finally {
            $null = $view.GetType().InvokeMember('Close', $method, $null, $view, $null)
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
        }
        $null = $database.GetType().InvokeMember('Commit', $method, $null, $database, $null)
    } finally {
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database)
    }
} finally {
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
}
$checked = & (Join-Path $PSScriptRoot 'Test-MsiInventory.ps1') -MsiPath $msi -Version $Version `
    -PublishDirectory $publish -ExpectedFiles $names -Architecture $target.Architecture
$checked | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'msi-inventory.json') -Encoding utf8
$package = Join-Path $output "Laywerty-$Version$($target.Suffix).msi"
Move-Item -LiteralPath $msi -Destination $package
[pscustomobject]@{
    Package = $package
    Size = (Get-Item -LiteralPath $package).Length
    Sha256 = (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
    Build = $build
    Version = $Version
}
