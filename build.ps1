$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir = Join-Path $projectRoot 'dist'
$outFile = Join-Path $distDir 'BoardTools.rhp'

if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir -Force | Out-Null
}

$installKey = Get-ItemProperty 'HKLM:\SOFTWARE\McNeel\Rhinoceros\8.0\Install' -ErrorAction Stop
$rhinoSys = $installKey.Path
if ([string]::IsNullOrWhiteSpace($rhinoSys) -or -not (Test-Path $rhinoSys)) {
    throw "Cannot locate Rhino 8 System directory from registry."
}

$rhinoCommon = Join-Path $rhinoSys 'RhinoCommon.dll'
$rhinoUI = Join-Path $rhinoSys 'Rhino.UI.dll'
$eto = Join-Path $rhinoSys 'Eto.dll'
$netstandard = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\netstandard.dll'

foreach ($dll in @($rhinoCommon, $rhinoUI, $eto, $netstandard)) {
    if (-not (Test-Path $dll)) {
        throw "Required reference DLL not found: $dll"
    }
}

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem -Path $projectRoot -Recurse -Filter '*.cs' | ForEach-Object { $_.FullName }

$cscArgs = @(
    '/nologo',
    '/target:library',
    "/out:$outFile",
    '/optimize+',
    '/codepage:65001',
    '/utf8output',
    '/warn:4',
    "/r:$rhinoCommon",
    "/r:$rhinoUI",
    "/r:$eto",
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    "/r:$netstandard"
) + $sources

Write-Host "Building BoardTools.rhp with $($sources.Count) source files..."
Write-Host "Rhino 8 System: $rhinoSys"

& $csc @cscArgs
$code = $LASTEXITCODE
if ($code -ne 0) {
    Write-Host "BUILD FAILED (exit code $code)" -ForegroundColor Red
    exit $code
}

$info = Get-Item $outFile
Write-Host "BUILD SUCCEEDED: $($info.FullName) ($($info.Length) bytes)" -ForegroundColor Green
exit 0
