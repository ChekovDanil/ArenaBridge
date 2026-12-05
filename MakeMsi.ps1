param(
    [Parameter(Mandatory)] [string] $Stage,
    [Parameter(Mandatory)] [string] $Work,
    [Parameter(Mandatory)] [string] $Output,
    [switch] $ReuseCabinet
)

$ErrorActionPreference = 'Stop'
$tables = Join-Path $Work 'msi-tables'
New-Item -ItemType Directory -Force $tables | Out-Null
$cab = 'arena-bridge.cab'
$ddf = Join-Path $Work 'payload.ddf'
$msi = Join-Path $Work ('ArenaBridge-' + [Guid]::NewGuid().ToString('N') + '.msi')

function New-Table([string] $name, [string] $columns, [string] $types, [string] $keys, [object[]] $rows) {
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add($columns.Replace('|', "`t"))
    $lines.Add($types.Replace('|', "`t"))
    $lines.Add($name + "`t" + $keys.Replace('|', "`t"))
    foreach ($row in $rows) { $lines.Add(($row -join "`t")) }
    [IO.File]::WriteAllLines((Join-Path $tables ($name + '.idt')), $lines, [Text.Encoding]::ASCII)
}

function Stable-Guid([string] $name) {
    $hash = [Security.Cryptography.MD5]::Create()
    try { return ([Guid]::new($hash.ComputeHash([Text.Encoding]::UTF8.GetBytes('ArenaBridge.Installer.' + $name)))).ToString('B').ToUpperInvariant() }
    finally { $hash.Dispose() }
}

$directory = @(
    ,@('TARGETDIR','','SourceDir')
    ,@('LocalAppDataFolder','TARGETDIR','.')
    ,@('ProgramsLocal','LocalAppDataFolder','Programs')
    ,@('INSTALLDIR','ProgramsLocal','ARENAB~1|ArenaBridge')
    ,@('RuntimeDir','INSTALLDIR','runtime')
    ,@('ProgramMenuFolder','TARGETDIR','.')
)
$component = @(
    ,@('AppFiles',(Stable-Guid 'Files'),'INSTALLDIR',260,'','AppReg')
    ,@('RuntimeFiles',(Stable-Guid 'Runtime'),'RuntimeDir',260,'','RuntimeReg')
    ,@('StartShortcut',(Stable-Guid 'Shortcut'),'ProgramMenuFolder',260,'','ShortcutReg')
)
$registry = @(
    ,@('AppReg',1,'Software\ArenaBridge\Installer','App','[INSTALLDIR]','AppFiles')
    ,@('RuntimeReg',1,'Software\ArenaBridge\Installer','Runtime','[RuntimeDir]','RuntimeFiles')
    ,@('ShortcutReg',1,'Software\ArenaBridge\Installer','Shortcut','#1','StartShortcut')
)
$features = @(
    ,@('Application','','Arena Bridge','Arena Bridge desktop application',1,1,'INSTALLDIR',0)
)
$featureComponents = @(
    ,@('Application','AppFiles')
    ,@('Application','RuntimeFiles')
    ,@('Application','StartShortcut')
)
$upgradeCode = '{AE12023D-F282-491E-A8D9-90CB337ED2B6}'
$productVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()
$properties = @(
    ,@('ProductName','Arena Bridge')
    ,@('ProductCode',(Stable-Guid ('Product.' + $productVersion)))
    ,@('UpgradeCode',$upgradeCode)
    ,@('ProductVersion',$productVersion)
    ,@('SecureCustomProperties','ARENAOLDER;ARENANEWER')
    ,@('Manufacturer','Arena Bridge')
    ,@('ProductLanguage','1033')
    ,@('ARPNOMODIFY','1')
    ,@('ARPNOREPAIR','1')
)
$upgrades = @(
    ,@($upgradeCode,'',$productVersion,'',0,'','ARENAOLDER')
    ,@($upgradeCode,$productVersion,'','',2,'','ARENANEWER')
)
$shortcut = ,@('ArenaBridgeLink','ProgramMenuFolder','ARENAB~1|Arena Bridge','StartShortcut','[#AppExecutable]','','Arena Bridge','','','','','INSTALLDIR')
$removeFolders = @(
    ,@('RemoveAppFolder','AppFiles','','INSTALLDIR',2)
    ,@('RemoveRuntimeFolder','RuntimeFiles','','RuntimeDir',2)
)
$sequence = @{
    FindRelatedProducts = 25; LaunchConditions = 100; CostInitialize = 800; FileCost = 900; CostFinalize = 1000;
    InstallValidate = 1400; InstallInitialize = 1500; RemoveExistingProducts = 1510; ProcessComponents = 1600;
    UnpublishFeatures = 1800; RemoveRegistryValues = 2600; RemoveShortcuts = 3200; RemoveFiles = 3500;
    RemoveFolders = 3600; InstallFiles = 4000; CreateShortcuts = 4500; WriteRegistryValues = 5000;
    RegisterUser = 6000; RegisterProduct = 6100; PublishFeatures = 6300; PublishProduct = 6400; InstallFinalize = 6600;
}
$actions = @($sequence.GetEnumerator() | Sort-Object Value | ForEach-Object {
    $condition = if ($_.Key -eq 'RemoveExistingProducts') { 'ARENAOLDER AND NOT Installed' } else { '' }
    ,@($_.Key,$condition,$_.Value)
})

$files = [Collections.Generic.List[object]]::new()
$cabinet = [Collections.Generic.List[string]]::new()
foreach ($line in @('.OPTION EXPLICIT', '.Set Cabinet=on', '.Set Compress=on', '.Set CompressionType=LZX',
    '.Set CompressionMemory=21', '.Set MaxDiskSize=0', ".Set CabinetNameTemplate=$cab", ".Set DiskDirectoryTemplate=$Work")) { $cabinet.Add($line) }
$index = 0
foreach ($folder in @($Stage, (Join-Path $Stage 'runtime'))) {
    foreach ($file in (Get-ChildItem -LiteralPath $folder -File | Sort-Object Name)) {
        $index++
        $id = if ($file.Name -eq 'ArenaBridge.exe') { 'AppExecutable' } else { 'File' + $index }
        $short = ('AR{0:D6}' -f $index) + $file.Extension.Substring(0, [Math]::Min(4, $file.Extension.Length))
        $componentName = if ($folder -eq $Stage) { 'AppFiles' } else { 'RuntimeFiles' }
        $files.Add(@($id,$componentName,($short + '|' + $file.Name),$file.Length,'','',16384,$index))
        $cabinet.Add('"' + $file.FullName + '" ' + $id)
    }
}
[IO.File]::WriteAllLines($ddf, $cabinet, [Text.Encoding]::ASCII)
if (!$ReuseCabinet) {
    Push-Location $Work
    try {
        & makecab.exe /V0 /F $ddf | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'makecab could not create the payload cabinet.' }
    } finally { Pop-Location }
}

New-Table Directory 'Directory|Directory_Parent|DefaultDir' 's72|S72|l255' 'Directory' $directory
New-Table Component 'Component|ComponentId|Directory_|Attributes|Condition|KeyPath' 's72|S38|s72|i2|S255|S72' 'Component' $component
New-Table Registry 'Registry|Root|Key|Name|Value|Component_' 's72|i2|l255|L255|L0|s72' 'Registry' $registry
New-Table Feature 'Feature|Feature_Parent|Title|Description|Display|Level|Directory_|Attributes' 's38|S38|L64|L255|I2|i2|S72|i2' 'Feature' $features
New-Table FeatureComponents 'Feature_|Component_' 's38|s72' 'Feature_|Component_' $featureComponents
New-Table Property 'Property|Value' 's72|l0' 'Property' $properties
New-Table Upgrade 'UpgradeCode|VersionMin|VersionMax|Language|Attributes|Remove|ActionProperty' 's38|S20|S20|S255|i4|S255|s72' 'UpgradeCode|VersionMin|VersionMax|Language|Attributes' $upgrades
New-Table Shortcut 'Shortcut|Directory_|Name|Component_|Target|Arguments|Description|Hotkey|Icon_|IconIndex|ShowCmd|WkDir' 's72|s72|l128|s72|s72|L255|L255|I2|S72|I2|I2|S72' 'Shortcut' $shortcut
New-Table RemoveFile 'FileKey|Component_|FileName|DirProperty|InstallMode' 's72|s72|L255|s72|i2' 'FileKey' $removeFolders
New-Table InstallExecuteSequence 'Action|Condition|Sequence' 's72|S255|I2' 'Action' $actions
New-Table LaunchCondition 'Condition|Description' 's255|l255' 'Condition' @(
    ,@('Installed OR (VersionNT64 AND VersionNT >= 603)','Arena Bridge requires a supported 64-bit Windows installation.')
    ,@('Installed OR NOT ARENANEWER','A newer version of Arena Bridge is already installed.')
)
New-Table File 'File|Component_|FileName|FileSize|Version|Language|Attributes|Sequence' 's72|s72|l255|i4|S72|S20|I2|i2' 'File' $files.ToArray()
New-Table Media 'DiskId|LastSequence|DiskPrompt|Cabinet|VolumeLabel|Source' 'i2|i2|L64|S255|S32|S72' 'DiskId' (,@(1,$index,'',('#' + $cab),'',''))

if (!('ArenaMsi.Database' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'MsiDatabase.cs') }
[ArenaMsi.Database]::Create($msi, $tables, (Join-Path $Work $cab))
Copy-Item -LiteralPath $msi -Destination $Output -Force
Get-Item -LiteralPath $Output | Select-Object FullName, Length
