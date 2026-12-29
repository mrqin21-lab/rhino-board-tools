$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$rhpPath = Join-Path $projectRoot 'dist\BoardTools.rhp'

if (-not (Test-Path $rhpPath)) {
    throw "RHP file not found: $rhpPath"
}

$installKey = Get-ItemProperty 'HKLM:\SOFTWARE\McNeel\Rhinoceros\8.0\Install' -ErrorAction Stop
$rhinoSys = $installKey.Path

$script:rhinoSysForResolve = $rhinoSys
$resolver = [System.ResolveEventHandler]{
    param($sender, $args)
    $name = (New-Object System.Reflection.AssemblyName($args.Name)).Name
    $candidate = Join-Path $script:rhinoSysForResolve ($name + '.dll')
    if (Test-Path $candidate) {
        return [System.Reflection.Assembly]::LoadFrom($candidate)
    }
    return $null
}
[System.AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)

[void][System.Reflection.Assembly]::LoadFrom((Join-Path $rhinoSys 'RhinoCommon.dll'))
[void][System.Reflection.Assembly]::LoadFrom((Join-Path $rhinoSys 'Eto.dll'))
[void][System.Reflection.Assembly]::LoadFrom((Join-Path $rhinoSys 'Rhino.UI.dll'))
$asm = [System.Reflection.Assembly]::LoadFrom($rhpPath)

$script:passed = 0
$script:failed = 0

function Assert-True($condition, $label) {
    if ($condition) {
        Write-Host "[PASS] $label" -ForegroundColor Green
        $script:passed++
    } else {
        Write-Host "[FAIL] $label" -ForegroundColor Red
        $script:failed++
    }
}

# 1. Assembly metadata & plugin/commands/panel reflection
$guidAttr = $asm.GetCustomAttributes([System.Runtime.InteropServices.GuidAttribute], $false)
Assert-True ($guidAttr.Count -eq 1 -and $guidAttr[0].Value -eq 'C4A81F26-9D3E-4B7A-8E15-6F20B4D7A391') 'Assembly Guid attribute matches'

$types = $asm.GetTypes()
$pluginTypes = @($types | Where-Object { $_.BaseType -ne $null -and $_.BaseType.FullName -eq 'Rhino.PlugIns.PlugIn' })
$cmdTypes = @($types | Where-Object { $_.BaseType -ne $null -and $_.BaseType.FullName -eq 'Rhino.Commands.Command' })
$panelTypes = @($types | Where-Object { $_.GetInterface('Rhino.UI.IPanel') -ne $null })

Assert-True ($pluginTypes.Count -eq 1) "Contains 1 PlugIn subclass (actual: $($pluginTypes.Count))"
Assert-True ($cmdTypes.Count -eq 13) "Contains 13 Command subclasses (actual: $($cmdTypes.Count))"
Assert-True ($panelTypes.Count -eq 1) "Contains 1 IPanel implementation (actual: $($panelTypes.Count))"
if ($panelTypes.Count -eq 1) {
    $pg = $panelTypes[0].GetCustomAttributes([System.Runtime.InteropServices.GuidAttribute], $false)
    Assert-True ($pg.Count -eq 1 -and -not [string]::IsNullOrEmpty($pg[0].Value)) 'Panel class has GuidAttribute'
}

# 2. SplitGeometryEngine.ComputeCutPairs tests (cursor accumulation, no shrink!)
$pUniform = [BoardTools.Core.SplitGeometryEngine]::ComputeCutPairs(2000.0, 10.0, $null, 600.0)
Assert-True ($pUniform.Count -eq 2) "Uniform 2000/600 gap=10 -> 2 cuts (actual: $($pUniform.Count))"
Assert-True ([Math]::Abs($pUniform[0].Low - 600.0) -lt 1e-6 -and [Math]::Abs($pUniform[0].High - 610.0) -lt 1e-6) 'First cut pair is [600, 610]'
Assert-True ([Math]::Abs($pUniform[1].Low - 1210.0) -lt 1e-6 -and [Math]::Abs($pUniform[1].High - 1220.0) -lt 1e-6) 'Second cut pair is [1210, 1220] (strict design thickness)'

$pZeroGap = [BoardTools.Core.SplitGeometryEngine]::ComputeCutPairs(1800.0, 0.0, $null, 600.0)
Assert-True ($pZeroGap.Count -eq 2 -and [Math]::Abs($pZeroGap[0].Low - $pZeroGap[0].High) -lt 1e-9) 'Gap=0 produces single-cut pairs (Low==High)'

$custom = New-Object 'System.Collections.Generic.List[double]'
$custom.Add(500.0)
$custom.Add(700.0)
$pCustom = [BoardTools.Core.SplitGeometryEngine]::ComputeCutPairs(2000.0, 5.0, $custom, 0.0)
Assert-True ($pCustom.Count -eq 2 -and [Math]::Abs($pCustom[1].Low - 1205.0) -lt 1e-6 -and [Math]::Abs($pCustom[1].High - 1210.0) -lt 1e-6) 'Custom thickness sequence accumulates accurately with gap'

$picks = New-Object 'System.Collections.Generic.List[double]'
$picks.Add(500.0)
$picks.Add(502.0) # overlaps gap=10
$picks.Add(1100.0)
$picks.Add(2100.0) # outside range
$pPick = [BoardTools.Core.SplitGeometryEngine]::ComputeCutPairsFromPicks(2000.0, $picks, 10.0)
Assert-True ($pPick.Count -eq 2 -and [Math]::Abs($pPick[0].Low - 500.0) -lt 1e-6 -and [Math]::Abs($pPick[1].Low - 1100.0) -lt 1e-6) 'ComputeCutPairsFromPicks filters overlap and out-of-range'

# 3. FlattenEngine signature & ThreePointPreviewConduit check (Plane ctor invokes native rhcommon_c.dll inside Rhino)
$feType = $asm.GetType('BoardTools.Core.FlattenEngine')
$buildMethod = $feType.GetMethod('BuildOrientedFlattenPlane')
$extractMethod = $feType.GetMethod('ExtractPlaneFromFace')
$tiltMethod = $feType.GetMethod('CheckTiltAnomaly')
$conduitType = $asm.GetType('BoardTools.Core.ThreePointPreviewConduit')
Assert-True ($buildMethod -ne $null -and $extractMethod -ne $null -and $tiltMethod -ne $null) 'FlattenEngine exposes core flatten and anomaly detection methods'
Assert-True ($conduitType -ne $null -and $conduitType.BaseType.FullName -eq 'Rhino.Display.DisplayConduit') 'ThreePointPreviewConduit inherits DisplayConduit'

# 4. FlattenEngine.CheckFlatnessOutliers tests
$zs = New-Object 'System.Collections.Generic.List[double]'
foreach ($v in @(18.0, 18.2, 17.9, 18.1, 68.5, 18.0)) { $zs.Add($v) }
$outliers = [BoardTools.Core.FlattenEngine]::CheckFlatnessOutliers($zs)
Assert-True ($outliers.Count -eq 1 -and $outliers[0] -eq 4) 'CheckFlatnessOutliers catches tilted piece (68.5mm vs ~18mm median)'

# 5. DocHelper.NaturalSortCompare tests
Assert-True ([BoardTools.Core.DocHelper]::NaturalSortCompare('A-2', 'A-10') -lt 0) 'NaturalSortCompare orders A-2 before A-10'
Assert-True ([BoardTools.Core.DocHelper]::NaturalSortCompare('B-01', 'A-99') -gt 0) 'NaturalSortCompare orders A-99 before B-01'

# 6. QuickCmdSyncHelper metadata count
Assert-True ([BoardTools.Core.QuickCmdSyncHelper]::AllTools.Length -eq 11) 'QuickCmdSyncHelper defines all 11 tools'

Write-Host ''
Write-Host "Summary: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) {
    exit 1
}
exit 0
