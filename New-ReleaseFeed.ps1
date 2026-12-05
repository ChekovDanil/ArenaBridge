param(
    [Parameter(Mandatory)] [string] $Installer,
    [Parameter(Mandatory)] [string] $OutputDirectory
)

$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Installer
if ($file.Name -notmatch '^Arena-Bridge-[0-9.]+-Setup-x64\.msi$') {
    throw 'Unexpected installer name.'
}
if (!('ArenaMsi.Database' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'MsiDatabase.cs') }
$version = [ArenaMsi.Database]::ReadProductVersion($file.FullName)
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid installer version.' }
$hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
$versionFolder = Join-Path (Join-Path $OutputDirectory 'releases') $version
New-Item -ItemType Directory -Force $versionFolder | Out-Null
$publishedFile = Join-Path $versionFolder $file.Name
if (Test-Path -LiteralPath $publishedFile) {
    if ((Get-FileHash -LiteralPath $publishedFile -Algorithm SHA256).Hash -ne $hash) { throw 'A different installer already exists at this version.' }
} else {
    Copy-Item -LiteralPath $file.FullName -Destination $publishedFile
}
$manifest = @{ version = $version; file = $file.Name; sha256 = $hash } | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'release.json'), $manifest, [Text.Encoding]::ASCII)
