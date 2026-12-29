$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$rhpMain = Join-Path $projectRoot 'dist\BoardTools.rhp'
$rhpNew = Join-Path $projectRoot 'dist\BoardTools.new.rhp'
$rhpPath = $rhpMain
if ((Test-Path $rhpNew) -and ((-not (Test-Path $rhpMain)) -or ((Get-Item $rhpNew).LastWriteTime -ge (Get-Item $rhpMain).LastWriteTime))) {
    $rhpPath = $rhpNew
}
Write-Host "Testing assembly: $rhpPath"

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

# 7. Large board triangle non-collinearity regression tests (>1000mm and >10000mm!)
Assert-True ([BoardTools.Core.FlattenEngine]::CheckTriangleNonCollinear(2000.0, 0.0, 0.0, 2000.0, 1200.0, 0.0)) '2000x1200mm board is NOT falsely flagged collinear'
Assert-True ([BoardTools.Core.FlattenEngine]::CheckTriangleNonCollinear(10000.0, 0.0, 0.0, 5000.0, 1500.0, 0.0)) '10000x1500mm large curved board is NOT falsely flagged collinear'
Assert-True (-not [BoardTools.Core.FlattenEngine]::CheckTriangleNonCollinear(2000.0, 0.0, 0.0, 1000.0, 0.2, 0.0)) 'Nearly collinear points are still rejected'

# 8. BoardSettings JSON round-trip & defaults
$s = New-Object BoardTools.Core.BoardSettings
$s.CopyOriginal = $false
$s.IsolateDuringPick = $true
$s.AutoTopMark = $false
$s.Gap = 125.5
$s.PerRow = 6
$s.AutoDirectMode = $false
$s.ClearOldDimSize = $true
$sJson = [BoardTools.Core.BoardSettings]::Serialize($s)
$s2 = [BoardTools.Core.BoardSettings]::Deserialize($sJson)
Assert-True ($s2.CopyOriginal -eq $false -and $s2.IsolateDuringPick -eq $true -and $s2.AutoTopMark -eq $false -and [Math]::Abs($s2.Gap - 125.5) -lt 1e-6 -and $s2.PerRow -eq 6 -and $s2.AutoDirectMode -eq $false -and $s2.ClearOldDimSize -eq $true) 'BoardSettings round-trip preserves all fields'

$sDef = [BoardTools.Core.BoardSettings]::Deserialize('{}')
Assert-True ($sDef.CopyOriginal -eq $true -and $sDef.IsolateDuringPick -eq $true -and $sDef.AutoTopMark -eq $true -and [Math]::Abs($sDef.Gap - 100.0) -lt 1e-6 -and $sDef.PerRow -eq 0 -and $sDef.AutoDirectMode -eq $true) 'Empty JSON defaults to CopyOriginal=true, Gap=100, AutoDirectMode=true'

# 9. BoardSettings ToolOrder & ToolPrefs round-trip and visibility filtering
$sAdv = New-Object BoardTools.Core.BoardSettings
$sAdv.ToolOrder.Add('BT_FlattenManual')
$sAdv.ToolOrder.Add('BT_DimSize')
$p1 = New-Object BoardTools.Core.ToolPref
$p1.CommandName = 'BT_FlattenManual'
$p1.CustomName = 'ManualFlat'
$p1.Alias = 'fp'
$p1.Hidden = $false
$p2 = New-Object BoardTools.Core.ToolPref
$p2.CommandName = 'BT_SingleSection'
$p2.CustomName = ''
$p2.Alias = ''
$p2.Hidden = $true
$sAdv.ToolPrefs.Add($p1)
$sAdv.ToolPrefs.Add($p2)

$advJson = [BoardTools.Core.BoardSettings]::Serialize($sAdv)
$sAdv2 = [BoardTools.Core.BoardSettings]::Deserialize($advJson)
Assert-True ($sAdv2.ToolOrder.Count -eq 2 -and $sAdv2.ToolOrder[0] -eq 'BT_FlattenManual' -and $sAdv2.ToolOrder[1] -eq 'BT_DimSize') 'ToolOrder round-trip matches'
$pref1 = $sAdv2.GetPref('BT_FlattenManual')
$pref2 = $sAdv2.GetPref('BT_SingleSection')
Assert-True ($pref1 -ne $null -and $pref1.CustomName -eq 'ManualFlat' -and $pref1.Alias -eq 'fp' -and $pref2 -ne $null -and $pref2.Hidden -eq $true) 'ToolPrefs round-trip preserves CustomName, Alias, Hidden'

$orderedAll = $sAdv2.GetOrderedTools($true)
$orderedVis = $sAdv2.GetOrderedTools($false)
Assert-True ($orderedAll.Count -eq 11 -and $orderedAll[0].CommandName -eq 'BT_FlattenManual' -and $orderedAll[1].CommandName -eq 'BT_DimSize') 'GetOrderedTools(true) puts custom order first and keeps all 11'
Assert-True ($orderedVis.Count -eq 10) 'GetOrderedTools(false) filters out hidden tool (actual: 10)'

$sAdv2.ResetLayoutAndVisibility()
Assert-True ($sAdv2.ToolOrder.Count -eq 0 -and $sAdv2.GetOrderedTools($false).Count -eq 11) 'ResetLayoutAndVisibility restores default order and all 11 visible'

# 10. BoardAliasHelper safe execution outside Rhino
$allAliases = [BoardTools.Core.BoardAliasHelper]::GetAllAliases()
Assert-True ($allAliases -ne $null) 'BoardAliasHelper.GetAllAliases returns non-null safely outside Rhino'
Assert-True ([BoardTools.Core.BoardAliasHelper]::NormalizeCommandToken('! _BT_SplitGap') -eq 'bt_splitgap') 'BoardAliasHelper.NormalizeCommandToken strips prefixes'

Write-Host ''
Write-Host "Summary: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) {
    exit 1
}
exit 0
