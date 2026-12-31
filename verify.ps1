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
Assert-True ($cmdTypes.Count -eq 15) "Contains 15 Command subclasses (actual: $($cmdTypes.Count))"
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
Assert-True ([BoardTools.Core.QuickCmdSyncHelper]::AllTools.Length -eq 13) 'QuickCmdSyncHelper defines all 13 tools'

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
Assert-True ($orderedAll.Count -eq 13 -and $orderedAll[0].CommandName -eq 'BT_FlattenManual' -and $orderedAll[1].CommandName -eq 'BT_DimSize') 'GetOrderedTools(true) puts custom order first and keeps all 13'
Assert-True ($orderedVis.Count -eq 12) 'GetOrderedTools(false) filters out hidden tool (actual: 12)'

$sAdv2.ResetLayoutAndVisibility()
Assert-True ($sAdv2.ToolOrder.Count -eq 0 -and $sAdv2.GetOrderedTools($false).Count -eq 13) 'ResetLayoutAndVisibility restores default order and all 13 visible'

# 10. BoardAliasHelper safe execution outside Rhino
$allAliases = [BoardTools.Core.BoardAliasHelper]::GetAllAliases()
Assert-True ($allAliases -ne $null) 'BoardAliasHelper.GetAllAliases returns non-null safely outside Rhino'
Assert-True ([BoardTools.Core.BoardAliasHelper]::NormalizeCommandToken('! _BT_SplitGap') -eq 'bt_splitgap') 'BoardAliasHelper.NormalizeCommandToken strips prefixes'

# 11. FlattenAlignToSourceZ default & round-trip
Assert-True ($sDef.FlattenAlignToSourceZ -eq $true) 'Empty JSON defaults FlattenAlignToSourceZ to true'
$sZ = New-Object BoardTools.Core.BoardSettings
$sZ.FlattenAlignToSourceZ = $false
$sZ2 = [BoardTools.Core.BoardSettings]::Deserialize([BoardTools.Core.BoardSettings]::Serialize($sZ))
Assert-True ($sZ2.FlattenAlignToSourceZ -eq $false) 'FlattenAlignToSourceZ round-trip preserves false'

# 12. BatchRotateEngine gap preservation & Z alignment math verification
$origBoxes = New-Object 'System.Collections.Generic.List[BoardTools.Core.BoxSpec]'
$origBoxes.Add((New-Object BoardTools.Core.BoxSpec(0, 0.0, 1000.0, 0.0, 500.0, -3500.0, -3480.0)))
$origBoxes.Add((New-Object BoardTools.Core.BoxSpec(1, 1100.0, 2100.0, 0.0, 500.0, -3500.0, -3480.0)))   # gap = 100
$origBoxes.Add((New-Object BoardTools.Core.BoxSpec(2, 2350.0, 3350.0, 0.0, 500.0, -3500.0, -3480.0)))   # gap = 250

$layout = [BoardTools.Core.BatchRotateEngine]::AnalyzeLayout($origBoxes)
Assert-True ($layout.Rows.Count -eq 1 -and $layout.Rows[0].ItemIndices.Count -eq 3) 'BatchRotateEngine detects 1 row of 3 boards'
Assert-True ([Math]::Abs($layout.Rows[0].GapsX[0] - 100.0) -lt 1e-6 -and [Math]::Abs($layout.Rows[0].GapsX[1] - 250.0) -lt 1e-6) 'Records exact per-pair gaps (100, 250)'

# Simulate 90deg planar rotation (width/depth swapped: 500x1000x20) + Z shifted to -3510
$rotBoxes = New-Object 'System.Collections.Generic.List[BoardTools.Core.BoxSpec]'
$rotBoxes.Add((New-Object BoardTools.Core.BoxSpec(0, 250.0, 750.0, -250.0, 750.0, -3510.0, -3490.0)))
$rotBoxes.Add((New-Object BoardTools.Core.BoxSpec(1, 1350.0, 1850.0, -250.0, 750.0, -3510.0, -3490.0)))
$rotBoxes.Add((New-Object BoardTools.Core.BoxSpec(2, 2600.0, 3100.0, -250.0, 750.0, -3510.0, -3490.0)))

$offsets = [BoardTools.Core.BatchRotateEngine]::ComputeRearrangedTranslations($layout, $rotBoxes, $origBoxes, $true, $true)
$new0MinX = $rotBoxes[0].MinX + $offsets[0][0]
$new0MaxX = $rotBoxes[0].MaxX + $offsets[0][0]
$new1MinX = $rotBoxes[1].MinX + $offsets[1][0]
$new1MaxX = $rotBoxes[1].MaxX + $offsets[1][0]
$new2MinX = $rotBoxes[2].MinX + $offsets[2][0]
$new0MinZ = $rotBoxes[0].MinZ + $offsets[0][2]

Assert-True ([Math]::Abs($new0MinX - 0.0) -lt 1e-6) 'First board keeps AnchorLeftX=0'
Assert-True ([Math]::Abs(($new1MinX - $new0MaxX) - 100.0) -lt 1e-6) 'Gap between board 0 and 1 stays exactly 100mm after rotation'
Assert-True ([Math]::Abs(($new2MinX - $new1MaxX) - 250.0) -lt 1e-6) 'Gap between board 1 and 2 stays exactly 250mm after rotation'
Assert-True ([Math]::Abs($new0MinZ - (-3500.0)) -lt 1e-6) 'Bottom Z aligns back to original -3500mm'

# 13. BoardSettings.FlattenRowAlignMode default & round-trip
Assert-True ($sDef.FlattenRowAlignMode -eq 0) 'Empty JSON defaults FlattenRowAlignMode to 0 (Bottom)'
$sRa1 = New-Object BoardTools.Core.BoardSettings
$sRa1.FlattenRowAlignMode = 1
$sRa1b = [BoardTools.Core.BoardSettings]::Deserialize([BoardTools.Core.BoardSettings]::Serialize($sRa1))
Assert-True ($sRa1b.FlattenRowAlignMode -eq 1) 'FlattenRowAlignMode round-trip preserves 1 (Center)'
$sRa2 = New-Object BoardTools.Core.BoardSettings
$sRa2.FlattenRowAlignMode = 2
$sRa2b = [BoardTools.Core.BoardSettings]::Deserialize([BoardTools.Core.BoardSettings]::Serialize($sRa2))
Assert-True ($sRa2b.FlattenRowAlignMode -eq 2) 'FlattenRowAlignMode round-trip preserves 2 (Top)'

# 14. BatchRotateEngine.ComputeLevelAngleDeg tests (positive/negative/reversed/90/coincident)
Assert-True ([Math]::Abs([BoardTools.Core.BatchRotateEngine]::ComputeLevelAngleDeg(100.0, 100.0) - (-45.0)) -lt 1e-6) 'ComputeLevelAngleDeg +45deg slope -> -45deg rotation'
Assert-True ([Math]::Abs([BoardTools.Core.BatchRotateEngine]::ComputeLevelAngleDeg(100.0, -100.0) - 45.0) -lt 1e-6) 'ComputeLevelAngleDeg -45deg slope -> +45deg rotation'
Assert-True ([Math]::Abs([BoardTools.Core.BatchRotateEngine]::ComputeLevelAngleDeg(-100.0, -100.0) - (-45.0)) -lt 1e-6) 'ComputeLevelAngleDeg reversed pick avoids 180deg flip'
Assert-True ([Math]::Abs([BoardTools.Core.BatchRotateEngine]::ComputeLevelAngleDeg(0.0, 100.0) - (-90.0)) -lt 1e-6) 'ComputeLevelAngleDeg vertical +Y -> -90deg'
Assert-True ([Math]::Abs([BoardTools.Core.BatchRotateEngine]::ComputeLevelAngleDeg(0.0, -100.0) - (-90.0)) -lt 1e-6) 'ComputeLevelAngleDeg vertical -Y -> -90deg (range (-90,90])'
Assert-True ([Math]::Abs([BoardTools.Core.BatchRotateEngine]::ComputeLevelAngleDeg(0.0, 0.0)) -lt 1e-9) 'ComputeLevelAngleDeg coincident points -> 0deg'

# 15. BuildCombinedRotationForPart method & TargetPartIndex filtering check (Transform avoids native rhcommon_c ctor)
$breType = $asm.GetType('BoardTools.Core.BatchRotateEngine')
$partRotMethod = $breType.GetMethod('BuildCombinedRotationForPart')
Assert-True ($partRotMethod -ne $null) 'BatchRotateEngine exposes BuildCombinedRotationForPart'
$stGlobal = New-Object BoardTools.Core.RotateStep(2, 90.0, 'G')
$stPart1 = New-Object BoardTools.Core.RotateStep(2, 15.0, 'P1', 1)
Assert-True ($stGlobal.TargetPartIndex -eq -1 -and $stPart1.TargetPartIndex -eq 1) 'RotateStep TargetPartIndex defaults to -1 and stores specific part index'

# 16. 7-param ComputeRearrangedTranslations: Bottom, customRefY, Top, multi-row
$alignOrig = New-Object 'System.Collections.Generic.List[BoardTools.Core.BoxSpec]'
$alignOrig.Add((New-Object BoardTools.Core.BoxSpec(0, 0.0, 500.0, 100.0, 400.0, 0.0, 18.0)))     # row0 height=300, minY=100, maxY=400
$alignOrig.Add((New-Object BoardTools.Core.BoxSpec(1, 600.0, 1100.0, 80.0, 580.0, 0.0, 18.0)))   # row0 height=500, gap=100
$alignOrig.Add((New-Object BoardTools.Core.BoxSpec(2, 0.0, 500.0, -500.0, -200.0, 0.0, 18.0)))   # row1 height=300, rowGap=280 (80 - (-200))
$alignOrig.Add((New-Object BoardTools.Core.BoxSpec(3, 650.0, 1150.0, -550.0, -150.0, 0.0, 18.0)))# row1 height=400, gap=150

$alignLayout = [BoardTools.Core.BatchRotateEngine]::AnalyzeLayout($alignOrig)
Assert-True ($alignLayout.Rows.Count -eq 2) 'AnalyzeLayout detects 2 rows'

$nullRefY = New-Object 'System.Nullable[double]'
$offBottom = [BoardTools.Core.BatchRotateEngine]::ComputeRearrangedTranslations($alignLayout, $alignOrig, $alignOrig, $true, $true, [BoardTools.Core.RowAlignMode]::Bottom, $nullRefY)
$b0MinY = $alignOrig[0].MinY + $offBottom[0][1]
$b1MinY = $alignOrig[1].MinY + $offBottom[1][1]
$b2MinY = $alignOrig[2].MinY + $offBottom[2][1]
$b3MinY = $alignOrig[3].MinY + $offBottom[3][1]
Assert-True ([Math]::Abs($b0MinY - 100.0) -lt 1e-6 -and [Math]::Abs($b1MinY - 100.0) -lt 1e-6) 'Bottom align levels row0 to first board bottom (Y=100)'
Assert-True ([Math]::Abs($b2MinY - $b3MinY) -lt 1e-6) 'Bottom align levels row1 boards together'
$row0Bottom = $b0MinY
$row1Top = [Math]::Max(($alignOrig[2].MaxY + $offBottom[2][1]), ($alignOrig[3].MaxY + $offBottom[3][1]))
Assert-True ([Math]::Abs(($row0Bottom - $row1Top) - $alignLayout.RowGapsY[0]) -lt 1e-6) 'Multi-row bottom align preserves exact row Y gap with no overlap'

$customRefY = New-Object 'System.Nullable[double]' 250.0
$offRef = [BoardTools.Core.BatchRotateEngine]::ComputeRearrangedTranslations($alignLayout, $alignOrig, $alignOrig, $true, $true, [BoardTools.Core.RowAlignMode]::Bottom, $customRefY)
Assert-True ([Math]::Abs(($alignOrig[0].MinY + $offRef[0][1]) - 250.0) -lt 1e-6 -and [Math]::Abs(($alignOrig[1].MinY + $offRef[1][1]) - 250.0) -lt 1e-6) 'Custom reference Y snaps row0 bottoms precisely to Y=250'

$offTop = [BoardTools.Core.BatchRotateEngine]::ComputeRearrangedTranslations($alignLayout, $alignOrig, $alignOrig, $true, $true, [BoardTools.Core.RowAlignMode]::Top, $nullRefY)
$t0MaxY = $alignOrig[0].MaxY + $offTop[0][1]
$t1MaxY = $alignOrig[1].MaxY + $offTop[1][1]
Assert-True ([Math]::Abs($t0MaxY - 400.0) -lt 1e-6 -and [Math]::Abs($t1MaxY - 400.0) -lt 1e-6) 'Top align levels row0 tops to first board top (Y=400)'

# 17. SmartSplit path-based cut distance & reflection tests (pure math, no rhcommon_c.dll)
$sgeType = $asm.GetType('BoardTools.Core.SplitGeometryEngine')
$conduitSplitType = $asm.GetType('BoardTools.Core.SmartSplitPreviewConduit')
Assert-True ($conduitSplitType -ne $null -and $conduitSplitType.BaseType.FullName -eq 'Rhino.Display.DisplayConduit') 'SmartSplitPreviewConduit inherits DisplayConduit'
Assert-True ($sgeType.GetMethod('SplitBrepByPath') -ne $null -and $sgeType.GetMethod('BuildPathCutStations') -ne $null -and $sgeType.GetMethod('BuildCutterForBrepAtStation') -ne $null) 'SplitGeometryEngine exposes path-based split methods'

# Open by count (4 pieces -> 3 cuts at 250, 500, 750)
$dOpenCnt = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(1000.0, $false, 0, 4, 0.0, 0, $false)
Assert-True ($dOpenCnt.Count -eq 3 -and [Math]::Abs($dOpenCnt[0] - 250.0) -lt 1e-6 -and [Math]::Abs($dOpenCnt[2] - 750.0) -lt 1e-6) 'Open ByCount 1000/4 -> 250, 500, 750'

# Closed by count (4 pieces -> 4 cuts at 0, 250, 500, 750)
$dClosedCnt = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(1000.0, $true, 0, 4, 0.0, 0, $false)
Assert-True ($dClosedCnt.Count -eq 4 -and [Math]::Abs($dClosedCnt[0] - 0.0) -lt 1e-6 -and [Math]::Abs($dClosedCnt[3] - 750.0) -lt 1e-6) 'Closed ByCount 1000/4 -> 0, 250, 500, 750'

# Open by length: KeepTail (2600/600 -> 600,1200,1800,2400)
$dTail = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2600.0, $false, 1, 0, 600.0, 0, $false)
Assert-True ($dTail.Count -eq 4 -and [Math]::Abs($dTail[0] - 600.0) -lt 1e-6 -and [Math]::Abs($dTail[3] - 2400.0) -lt 1e-6) 'KeepTail 2600/600 -> 600, 1200, 1800, 2400'

# Open by length: KeepTail reversed (2600/600 -> 200,800,1400,2000)
$dTailRev = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2600.0, $false, 1, 0, 600.0, 0, $true)
Assert-True ($dTailRev.Count -eq 4 -and [Math]::Abs($dTailRev[0] - 200.0) -lt 1e-6 -and [Math]::Abs($dTailRev[3] - 2000.0) -lt 1e-6) 'KeepTail reversed 2600/600 -> 200, 800, 1400, 2000'

# Open by length: MergeLast (2600/600 -> 600,1200,1800) & insufficient (<2*step)
$dMerge = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2600.0, $false, 1, 0, 600.0, 1, $false)
Assert-True ($dMerge.Count -eq 3 -and [Math]::Abs($dMerge[2] - 1800.0) -lt 1e-6) 'MergeLast 2600/600 -> 600, 1200, 1800'
$dMergeShort = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(1000.0, $false, 1, 0, 600.0, 1, $false)
Assert-True ($dMergeShort.Count -eq 0) 'MergeLast 1000/600 (<2*step) -> 0 cuts'

# Open by length: Symmetric
# 2600/600 -> rem=200, halfRem=100 < 150 -> absorb 1 full block -> 400, 1000, 1600, 2200
$dSym2600 = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2600.0, $false, 1, 0, 600.0, 2, $false)
Assert-True ($dSym2600.Count -eq 4 -and [Math]::Abs($dSym2600[0] - 400.0) -lt 1e-6 -and [Math]::Abs($dSym2600[3] - 2200.0) -lt 1e-6) 'Symmetric 2600/600 avoids slivers -> 400, 1000, 1600, 2200'

# 2800/600 -> rem=400, halfRem=200 >= 150 -> 200, 800, 1400, 2000, 2600
$dSym2800 = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2800.0, $false, 1, 0, 600.0, 2, $false)
Assert-True ($dSym2800.Count -eq 5 -and [Math]::Abs($dSym2800[0] - 200.0) -lt 1e-6 -and [Math]::Abs($dSym2800[4] - 2600.0) -lt 1e-6) 'Symmetric 2800/600 -> 200, 800, 1400, 2000, 2600'

# 2400/600 exact -> 600, 1200, 1800
$dSym2400 = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2400.0, $false, 1, 0, 600.0, 2, $false)
Assert-True ($dSym2400.Count -eq 3 -and [Math]::Abs($dSym2400[0] - 600.0) -lt 1e-6 -and [Math]::Abs($dSym2400[2] - 1800.0) -lt 1e-6) 'Symmetric 2400/600 exact -> 600, 1200, 1800'

# 700/600 (fullCount=1, halfRem=50 < 150) -> single centered cut at 350
$dSym700 = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(700.0, $false, 1, 0, 600.0, 2, $false)
Assert-True ($dSym700.Count -eq 1 -and [Math]::Abs($dSym700[0] - 350.0) -lt 1e-6) 'Symmetric 700/600 fallback -> single cut at 350'

# Closed by length: KeepTail (2600/600 -> 0, 600, 1200, 1800, 2400) & reversed (0, 200, 800, 1400, 2000)
$dClosedLen = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2600.0, $true, 1, 0, 600.0, 0, $false)
Assert-True ($dClosedLen.Count -eq 5 -and [Math]::Abs($dClosedLen[0] - 0.0) -lt 1e-6 -and [Math]::Abs($dClosedLen[4] - 2400.0) -lt 1e-6) 'Closed KeepTail 2600/600 -> 0, 600, 1200, 1800, 2400'
$dClosedRev = [BoardTools.Core.SplitGeometryEngine]::ComputeArcLengthCutDistances(2600.0, $true, 1, 0, 600.0, 0, $true)
Assert-True ($dClosedRev.Count -eq 5 -and [Math]::Abs($dClosedRev[0] - 0.0) -lt 1e-6 -and [Math]::Abs($dClosedRev[1] - 200.0) -lt 1e-6 -and [Math]::Abs($dClosedRev[4] - 2000.0) -lt 1e-6) 'Closed KeepTail reversed 2600/600 -> 0, 200, 800, 1400, 2000'

# 18. ModelRepairEngine & new commands reflection + pure math tests
$mreType = $asm.GetType('BoardTools.Core.ModelRepairEngine')
Assert-True ($mreType -ne $null) 'ModelRepairEngine type exists'
Assert-True (@($mreType.GetMethods() | Where-Object { $_.Name -eq 'CleanMesh' }).Count -ge 1 -and $mreType.GetMethod('CleanBreps') -ne $null -and $mreType.GetMethod('ShrinkWrapObjects') -ne $null) 'ModelRepairEngine exposes CleanMesh, CleanBreps, ShrinkWrapObjects'
Assert-True ($mreType.GetMethod('ForceCapMesh') -ne $null -and $mreType.GetMethod('ForceCapBrep') -ne $null -and $mreType.GetMethod('ExtrudeReliefToBackPlane') -ne $null) 'ModelRepairEngine exposes ForceCapMesh, ForceCapBrep, ExtrudeReliefToBackPlane'
Assert-True ($mreType.GetMethod('SplitMeshByPath') -ne $null -and $mreType.GetMethod('SplitBrepByClosedLoop') -ne $null -and $mreType.GetMethod('SplitMeshByClosedLoop') -ne $null) 'ModelRepairEngine exposes mesh path split and closed-loop cutout methods'
Assert-True ($asm.GetType('BoardTools.Commands.ModelRepairCommand') -ne $null -and $asm.GetType('BoardTools.Commands.ForceCapCommand') -ne $null) 'ModelRepairCommand and ForceCapCommand exist'

# RecommendShrinkWrapEdgeLength bounds & quality levels (relief-tuned)
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(1200.0, 0) - 1.0) -lt 1e-6) 'ShrinkWrap Fine 1200 -> 1.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(100.0, 0) - 0.5) -lt 1e-6) 'ShrinkWrap Fine clamps min 0.5'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(10000.0, 0) - 2.0) -lt 1e-6) 'ShrinkWrap Fine clamps max 2.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(1800.0, 1) - 3.0) -lt 1e-6) 'ShrinkWrap Standard 1800 -> 3.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(50.0, 1) - 1.0) -lt 1e-6) 'ShrinkWrap Standard clamps min 1.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(6000.0, 1) - 4.0) -lt 1e-6) 'ShrinkWrap Standard clamps max 4.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(1500.0, 2) - 5.0) -lt 1e-6) 'ShrinkWrap Fast 1500 -> 5.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(100.0, 2) - 2.0) -lt 1e-6) 'ShrinkWrap Fast clamps min 2.0'
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::RecommendShrinkWrapEdgeLength(9000.0, 2) - 8.0) -lt 1e-6) 'ShrinkWrap Fast clamps max 8.0'

# ClipMeshByPlane & 7-param CleanMesh reflection + IsConvexPolygon2D pure math tests
Assert-True ($mreType.GetMethod('ClipMeshByPlane') -ne $null -and $mreType.GetMethod('ComputeLocalMeshCutBounds') -ne $null) 'ModelRepairEngine exposes ClipMeshByPlane and ComputeLocalMeshCutBounds'
$cleanMethods = @($mreType.GetMethods() | Where-Object { $_.Name -eq 'CleanMesh' })
Assert-True (($cleanMethods | Where-Object { $_.GetParameters().Length -eq 7 }).Count -eq 1) 'ModelRepairEngine exposes 7-param CleanMesh with extractNonManifold'
$cvxX = [double[]]@(0.0, 100.0, 100.0, 0.0)
$cvxY = [double[]]@(0.0, 0.0, 100.0, 100.0)
Assert-True ([BoardTools.Core.ModelRepairEngine]::IsConvexPolygon2D($cvxX, $cvxY)) 'IsConvexPolygon2D returns true for rectangle'
$cncX = [double[]]@(0.0, 100.0, 100.0, 40.0, 40.0, 0.0)
$cncY = [double[]]@(0.0, 0.0, 40.0, 40.0, 100.0, 100.0)
Assert-True (-not [BoardTools.Core.ModelRepairEngine]::IsConvexPolygon2D($cncX, $cncY)) 'IsConvexPolygon2D returns false for concave L-shape'

# SignedArea2D & PointInPolygon2D
$sqX = [double[]]@(0.0, 10.0, 10.0, 0.0)
$sqY = [double[]]@(0.0, 0.0, 10.0, 10.0)
Assert-True ([Math]::Abs([BoardTools.Core.ModelRepairEngine]::SignedArea2D($sqX, $sqY) - 100.0) -lt 1e-6) 'SignedArea2D CCW 10x10 square = +100'
Assert-True ([BoardTools.Core.ModelRepairEngine]::PointInPolygon2D(5.0, 5.0, $sqX, $sqY)) 'PointInPolygon2D detects interior point'
Assert-True (-not [BoardTools.Core.ModelRepairEngine]::PointInPolygon2D(15.0, 5.0, $sqX, $sqY)) 'PointInPolygon2D rejects exterior point'

# ClassifyPlanarLoops2D: outer + 1 hole
$lXs1 = New-Object 'System.Collections.Generic.List[double[]]'
$lYs1 = New-Object 'System.Collections.Generic.List[double[]]'
$lXs1.Add([double[]]@(0.0, 100.0, 100.0, 0.0))
$lYs1.Add([double[]]@(0.0, 0.0, 100.0, 100.0))
$lXs1.Add([double[]]@(20.0, 80.0, 80.0, 20.0))
$lYs1.Add([double[]]@(20.0, 20.0, 80.0, 80.0))
$grp1 = [BoardTools.Core.ModelRepairEngine]::ClassifyPlanarLoops2D($lXs1, $lYs1)
Assert-True ($grp1.Count -eq 1 -and $grp1[0].OuterIndex -eq 0 -and $grp1[0].HoleIndices.Count -eq 1 -and $grp1[0].HoleIndices[0] -eq 1) 'ClassifyPlanarLoops2D pairs outer + hole'

# ClassifyPlanarLoops2D: two disjoint outers
$lXs2 = New-Object 'System.Collections.Generic.List[double[]]'
$lYs2 = New-Object 'System.Collections.Generic.List[double[]]'
$lXs2.Add([double[]]@(0.0, 10.0, 10.0, 0.0))
$lYs2.Add([double[]]@(0.0, 0.0, 10.0, 10.0))
$lXs2.Add([double[]]@(50.0, 60.0, 60.0, 50.0))
$lYs2.Add([double[]]@(0.0, 0.0, 10.0, 10.0))
$grp2 = [BoardTools.Core.ModelRepairEngine]::ClassifyPlanarLoops2D($lXs2, $lYs2)
Assert-True ($grp2.Count -eq 2 -and $grp2[0].HoleIndices.Count -eq 0 -and $grp2[1].HoleIndices.Count -eq 0) 'ClassifyPlanarLoops2D keeps 2 disjoint outers separate'

# ClassifyPlanarLoops2D: 3-level nested outer -> hole -> island
$lXs3 = New-Object 'System.Collections.Generic.List[double[]]'
$lYs3 = New-Object 'System.Collections.Generic.List[double[]]'
$lXs3.Add([double[]]@(0.0, 100.0, 100.0, 0.0))
$lYs3.Add([double[]]@(0.0, 0.0, 100.0, 100.0))
$lXs3.Add([double[]]@(10.0, 90.0, 90.0, 10.0))
$lYs3.Add([double[]]@(10.0, 10.0, 90.0, 90.0))
$lXs3.Add([double[]]@(30.0, 70.0, 70.0, 30.0))
$lYs3.Add([double[]]@(30.0, 30.0, 70.0, 70.0))
$grp3 = [BoardTools.Core.ModelRepairEngine]::ClassifyPlanarLoops2D($lXs3, $lYs3)
Assert-True ($grp3.Count -eq 2 -and $grp3[0].OuterIndex -eq 0 -and $grp3[0].HoleIndices.Count -eq 1 -and $grp3[0].HoleIndices[0] -eq 1 -and $grp3[1].OuterIndex -eq 2 -and $grp3[1].HoleIndices.Count -eq 0) 'ClassifyPlanarLoops2D handles 3-level nested outer -> hole -> island'

Write-Host ''
Write-Host "Summary: $script:passed passed, $script:failed failed"
if ($script:failed -gt 0) {
    exit 1
}
exit 0
