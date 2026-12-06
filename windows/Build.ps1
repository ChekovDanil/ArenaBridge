param(
    [Parameter(Mandatory)] [string] $UnrealPython,
    [Parameter(Mandatory)] [string] $Cloudflared,
    [Parameter(Mandatory)] [string] $ApacheLicense,
    [Parameter(Mandatory)] [string] $Output,
    [string] $UpdateFeedUrl = ''
)

$ErrorActionPreference = 'Stop'
$source = $PSScriptRoot
$bridgeSource = Join-Path (Split-Path -Parent $source) 'bridge'
$build = Join-Path $source 'build'
$stage = Join-Path $build 'stage'
$runtime = Join-Path $stage 'runtime'
New-Item -ItemType Directory -Force $build, $stage, $runtime | Out-Null
$framework = Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$roslyn = Get-ChildItem (Join-Path $env:ProgramFiles 'dotnet\sdk') -Directory | Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$roslyn) { throw 'A .NET SDK with Roslyn is required.' }

$signature = Get-AuthenticodeSignature -LiteralPath $Cloudflared
if ($signature.Status -ne 'Valid' -or ($signature.SignerCertificate.Subject -notmatch 'Cloudflare, Inc\.')) {
    throw 'The Cloudflare Authenticode signature could not be verified.'
}
if ((Get-FileHash -LiteralPath $Cloudflared).Hash -ne 'D5C1D82031DA6253DCDCFF64C944CD0FE063016EDEB2E4FD088075FC9BD52D0A') {
    throw 'The SHA-256 does not match the reviewed Cloudflare binary.'
}

Add-Type -AssemblyName System.Drawing
$iconPath = Join-Path $build 'ArenaBridge.ico'
$bitmap = [Drawing.Bitmap]::new(32,32)
$drawing = [Drawing.Graphics]::FromImage($bitmap)
$drawing.Clear([Drawing.Color]::FromArgb(22,30,39))
$pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(139,195,183), 3)
$drawing.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
$drawing.DrawLine($pen, 7, 23, 16, 8)
$drawing.DrawLine($pen, 16, 8, 25, 23)
$drawing.DrawLine($pen, 12, 19, 20, 19)
$icon = [Drawing.Icon]::FromHandle($bitmap.GetHicon())
$iconStream = [IO.File]::Create($iconPath)
try { $icon.Save($iconStream) } finally { $iconStream.Dispose(); $icon.Dispose(); $pen.Dispose(); $drawing.Dispose(); $bitmap.Dispose() }

$references = @('mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.Web.Extensions','System.Management','System.Net.Http','Accessibility') |
    ForEach-Object { '/r:' + (Join-Path $framework ($_ + '.dll')) }
$executable = Join-Path $stage 'ArenaBridge.exe'
$version = (Get-Content -LiteralPath (Join-Path $source 'VERSION') -Raw).Trim()
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'Invalid release version.' }
$versionSource = Join-Path $build 'AssemblyVersion.cs'
[IO.File]::WriteAllText($versionSource, ('[assembly: System.Reflection.AssemblyVersion("{0}.0")]' -f $version))
$manifest = Join-Path $build 'app.manifest'
$manifestText = Get-Content -LiteralPath (Join-Path $source 'app.manifest') -Raw
[IO.File]::WriteAllText($manifest, ($manifestText -replace '(<assemblyIdentity version=")[^"]+', ('${1}' + $version + '.0')))
if ($UpdateFeedUrl -ne '') {
    $feed = [Uri]$UpdateFeedUrl
    if (!$feed.IsAbsoluteUri -or $feed.Scheme -ne 'https' -or $feed.IsLoopback -or
        $feed.UserInfo -or $feed.Query -or $feed.Fragment -or !$feed.AbsolutePath.EndsWith('/release.json')) {
        throw 'UpdateFeedUrl must be an HTTPS URL ending in /release.json.'
    }
}
[IO.File]::WriteAllText((Join-Path $stage 'updates.url'), $UpdateFeedUrl)
& dotnet $roslyn /nologo /target:winexe /platform:x64 /nostdlib /codepage:65001 /optimize+ /deterministic+ @references `
    ('/out:' + $executable) ('/win32manifest:' + $manifest) ('/win32icon:' + $iconPath) `
    (Join-Path $source 'App.cs') (Join-Path $source 'Discovery.cs') (Join-Path $source 'Catalog.cs') (Join-Path $source 'RemoteConnection.cs') `
    (Join-Path $source 'ReleaseUpdates.cs') (Join-Path $source 'FolderPicker.cs') $versionSource
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }

foreach ($name in @('bridge.py', 'quick-tunnel.yml')) { Copy-Item -LiteralPath (Join-Path $bridgeSource $name) -Destination $stage -Force }
foreach ($name in @('project_tools.py', 'browser_mcp.py', 'context7_mcp.py')) { Copy-Item -LiteralPath (Join-Path $bridgeSource $name) -Destination $runtime -Force }
Copy-Item -LiteralPath $Cloudflared -Destination (Join-Path $stage 'cloudflared.exe') -Force
Copy-Item -LiteralPath $ApacheLicense -Destination (Join-Path $stage 'Cloudflared-License.txt') -Force
foreach ($name in @('python.exe','python3.dll','python311.dll','vcruntime140.dll','vcruntime140_1.dll')) {
    Copy-Item -LiteralPath (Join-Path $UnrealPython $name) -Destination $runtime -Force
}
Copy-Item -LiteralPath (Join-Path $UnrealPython 'LICENSE.txt') -Destination (Join-Path $runtime 'Python-License.txt') -Force
foreach ($name in @('_socket.pyd','select.pyd','_queue.pyd','_bz2.pyd','_lzma.pyd','_ssl.pyd','_hashlib.pyd','libcrypto-3.dll','libssl-3.dll','unicodedata.pyd')) {
    Copy-Item -LiteralPath (Join-Path $UnrealPython "DLLs\$name") -Destination $runtime -Force
}
[IO.File]::WriteAllLines((Join-Path $runtime 'python311._pth'), @('python311.zip','.'), [Text.Encoding]::ASCII)
& (Join-Path $UnrealPython 'python.exe') -I -B (Join-Path $source 'pack_runtime.py') (Join-Path $UnrealPython 'Lib') (Join-Path $runtime 'python311.zip')
if ($LASTEXITCODE -ne 0) { throw 'Packaging the Python library failed.' }
& (Join-Path $runtime 'python.exe') -I -B -c 'import http.server, ssl, threading, queue, platform, secrets, project_tools, browser_mcp, context7_mcp; print(platform.python_version())'
if ($LASTEXITCODE -ne 0) { throw 'The packaged Python runtime does not start.' }

& (Join-Path $source 'MakeMsi.ps1') -Stage $stage -Work $build -Output $Output
