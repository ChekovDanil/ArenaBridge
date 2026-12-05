param(
    [Parameter(Mandatory)] [string] $UnrealPython,
    [Parameter(Mandatory)] [string] $Blender,
    [Parameter(Mandatory)] [string] $BlenderScene
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root 'build\stage'
$results = Join-Path $root ('build\matrix-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $results | Out-Null
$framework = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8'
$compiler = Get-ChildItem (Join-Path $env:ProgramFiles 'dotnet\sdk') -Directory | Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$compiler) { throw 'A .NET SDK with Roslyn is required.' }
$references = @('mscorlib','System','System.Core','System.Windows.Forms','System.Drawing','System.Web.Extensions',
    'System.Management','System.Net.Http','Accessibility') | ForEach-Object { '/r:' + (Join-Path $framework ($_ + '.dll')) }
$sources = @('App.cs','Discovery.cs','Catalog.cs','RemoteConnection.cs','ReleaseUpdates.cs','FolderPicker.cs') |
    ForEach-Object { Join-Path $root $_ }
$assemblyVersion = Join-Path $root 'build\AssemblyVersion.cs'
foreach ($test in @('WindowsMatrix','SessionUiMatrix','RemoteMatrix','UpdateMatrix')) {
    $testDirectory = $results
    $arguments = @($results)
    if ($test -eq 'SessionUiMatrix') {
        $testDirectory = Join-Path $results 'ui-fixture'
        New-Item -ItemType Directory -Path $testDirectory | Out-Null
        foreach ($name in @('bridge.py', 'quick-tunnel.yml', 'runtime')) {
            Copy-Item -LiteralPath (Join-Path $stage $name) -Destination $testDirectory -Recurse
        }
        $arguments += '--flow'
    }
    $executable = Join-Path $testDirectory ($test + '.exe')
    & dotnet $compiler /nologo /target:exe /nostdlib /codepage:65001 @references @sources $assemblyVersion ('/out:' + $executable) ('/main:' + $test) (Join-Path $PSScriptRoot ($test + '.cs'))
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed for $test." }
    if ($test -eq 'SessionUiMatrix') {
        Copy-Item -LiteralPath $executable -Destination (Join-Path $testDirectory 'cloudflared.exe')
    }
    & $executable @arguments
    if ($LASTEXITCODE -ne 0) { throw "$test failed." }
}
& $UnrealPython -I -B (Join-Path $root 'Smoke.py') $stage $results $Blender $BlenderScene
if ($LASTEXITCODE -ne 0) { throw 'MCP process tests failed.' }
& $UnrealPython -I -B (Join-Path $root 'Smoke.py') --windows-relay $stage $results (Join-Path $results 'WindowsMatrix.exe')
if ($LASTEXITCODE -ne 0) { throw 'Windows-to-worker readiness tests failed.' }
& $UnrealPython -I -B (Join-Path $root 'Smoke.py') --offline $stage $results
if ($LASTEXITCODE -ne 0) { throw 'MCP in-process tests failed.' }
Write-Output 'Arena Bridge matrix passed.'
