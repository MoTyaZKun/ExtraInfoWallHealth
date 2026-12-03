[CmdletBinding()]
param([string]$Root = (Join-Path $PSScriptRoot '..'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$rootPath = (Resolve-Path -LiteralPath $Root).ProviderPath

function Resolve-ModResource([string]$Resource) {
    $prefix = '%ModDir%/'
    if (!$Resource.StartsWith($prefix, [StringComparison]::Ordinal)) {
        throw "Expected a package-relative path, got '$Resource'."
    }
    $path = [IO.Path]::GetFullPath((Join-Path $rootPath $Resource.Substring($prefix.Length)))
    $relative = [IO.Path]::GetRelativePath($rootPath, $path) -replace '\\', '/'
    if ($relative -eq '..' -or $relative.StartsWith('../') -or [IO.Path]::IsPathRooted($relative)) {
        throw "Resource is outside the package: '$Resource'."
    }
    if (!(Test-Path -LiteralPath $path)) {
        throw "Missing resource '$Resource'."
    }
    return $path
}

function Read-ModXml([string]$Path, [string]$ExpectedRoot) {
    $xml = [xml][IO.File]::ReadAllText($Path)
    if ($null -eq $xml.DocumentElement -or $xml.DocumentElement.LocalName -cne $ExpectedRoot) {
        throw "Expected <$ExpectedRoot> in '$Path'."
    }
    return $xml.DocumentElement
}

$package = Read-ModXml (Join-Path $rootPath 'filelist.xml') 'contentpackage'
$name = $package.GetAttribute('name')
$version = $package.GetAttribute('modversion')
if (!$name -or $version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'filelist.xml must declare a package name and a three-part modversion.'
}

$translations = @{}
$registeredFiles = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($entry in $package.SelectNodes('*')) {
    $path = Resolve-ModResource ($entry.GetAttribute('file'))
    if ($entry.Name -cne 'Text') { continue }

    [void]$registeredFiles.Add($entry.GetAttribute('file'))
    $texts = Read-ModXml $path 'infotexts'
    $language = $texts.GetAttribute('language')
    if (!$language -or $translations.ContainsKey($language)) {
        throw "Missing or duplicate language '$language' in '$path'."
    }

    $keys = @{}
    foreach ($text in $texts.SelectNodes('*')) {
        if ($keys.ContainsKey($text.Name) -or [string]::IsNullOrWhiteSpace($text.InnerText)) {
            throw "Duplicate or empty translation '$($text.Name)' in '$path'."
        }
        $keys[$text.Name] = $true
    }
    $translations[$language] = $keys
}
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $rootPath 'Localization') -File -Filter '*.xml') {
    if (!$registeredFiles.Contains("%ModDir%/Localization/$($file.Name)")) {
        throw "Unregistered localization '$($file.Name)'."
    }
}
if (!$translations.ContainsKey('English')) {
    throw 'English localization is missing.'
}
foreach ($language in $translations.Keys) {
    $difference = Compare-Object @($translations['English'].Keys) @($translations[$language].Keys)
    if ($difference) {
        throw "$language localization keys differ from English: $($difference.InputObject -join ', ')."
    }
}

$modConfigNode = $package.SelectSingleNode('Other[@file="%ModDir%/ModConfig.xml"]')
if ($null -eq $modConfigNode) {
    throw 'ModConfig.xml is missing from filelist.xml.'
}
$modConfig = Read-ModXml (Resolve-ModResource ($modConfigNode.GetAttribute('file'))) 'ModConfig'
$assemblies = @($modConfig.SelectNodes('Assembly'))
if ($assemblies.Count -eq 0) {
    throw 'ModConfig.xml declares no assemblies.'
}
foreach ($assembly in $assemblies) {
    foreach ($attribute in 'Name', 'FriendlyName') {
        $assemblyName = $assembly.GetAttribute($attribute)
        if ($assemblyName -match '[:/\\]') {
            throw "Invalid assembly name '$assemblyName' in ModConfig.xml ($attribute)."
        }
    }
    if ($assembly.HasAttribute('Folder')) {
        $sources = Resolve-ModResource ($assembly.GetAttribute('Folder'))
        if (!(Get-ChildItem -LiteralPath $sources -Filter '*.cs' -File -Recurse | Select-Object -First 1)) {
            throw "Assembly source folder '$sources' contains no C# files."
        }
    } else {
        $null = Resolve-ModResource ($assembly.GetAttribute('File'))
    }
}

$settingPrefix = [Xml.XmlConvert]::EncodeLocalName($name)
$hudStyleFound = $false
foreach ($entry in $modConfig.SelectNodes('Config')) {
    $config = Read-ModXml (Resolve-ModResource ($entry.GetAttribute('File'))) 'Configuration'
    foreach ($setting in $config.SelectNodes('Settings/Setting[@Type="listString"]')) {
        $settingName = $setting.GetAttribute('Name')
        $options = @($setting.SelectNodes('Values/Value') | ForEach-Object { $_.GetAttribute('Value') })
        if (!$settingName -or !$options.Count -or '' -in $options -or
            @($options | Sort-Object -Unique).Count -ne $options.Count -or
            $setting.GetAttribute('Value') -cnotin $options) {
            throw "Invalid list options or default for setting '$settingName'."
        }
        if ($settingName -ceq 'HudButtonStyle') {
            if ($hudStyleFound -or $entry.GetAttribute('Target') -cne 'Client' -or
                'New' -cnotin $options -or 'Legacy' -cnotin $options) {
                throw 'HudButtonStyle must be declared once for the client and offer New and Legacy.'
            }
            $hudStyleFound = $true
        }

        $displayKey = "$settingPrefix.$([Xml.XmlConvert]::EncodeLocalName($settingName))"
        $requiredKeys = @("$displayKey.DisplayName") + @($options | ForEach-Object {
            "$displayKey.$([Xml.XmlConvert]::EncodeLocalName($_)).DisplayName"
        })
        foreach ($language in $translations.Keys) {
            foreach ($key in $requiredKeys) {
                if (!$translations[$language].ContainsKey($key)) {
                    throw "Missing '$key' in $language localization."
                }
            }
        }
    }
}
if (!$hudStyleFound) {
    throw 'HudButtonStyle is missing from the LuaCs configuration.'
}
Write-Host "Validated $name $version with $($translations.Count) localizations."
