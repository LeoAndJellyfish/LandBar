#requires -Version 5.1
# Synthetic rectangles only. No desktop, window enumeration or user configuration access.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../../samples/screen-layout/Layout.cs'
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Add-Type -Path $source -ReferencedAssemblies 'System.Drawing'
} else {
    Add-Type -Path $source
}

function Assert-Plan([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function Assert-Tiling([Drawing.Rectangle] $Screen, [Drawing.Rectangle[]] $Plan, [int] $Count, [int] $Gap) {
    Assert-Plan ($Plan.Length -eq $Count) 'Window count changed.'
    $area = 0L
    for ($i = 0; $i -lt $Count; ++$i) {
        $r = $Plan[$i]
        Assert-Plan ($r.Width -gt 0 -and $r.Height -gt 0 -and $Screen.Contains($r)) "Invalid tile $r on $Screen."
        # Extending each tile into its bottom/right gutters should cover the extended screen exactly.
        $area += ($r.Width + $Gap) * ($r.Height + $Gap)
        for ($j = 0; $j -lt $i; ++$j) {
            $s = $Plan[$j]
            if ($r.Right + $Gap -gt $s.Left -and $s.Right + $Gap -gt $r.Left -and
                $r.Bottom + $Gap -gt $s.Top -and $s.Bottom + $Gap -gt $r.Top) {
                throw "Tiles overlap or violate spacing: $r and $s on $Screen."
            }
        }
    }
    Assert-Plan ($area -eq ($Screen.Width + $Gap) * ($Screen.Height + $Gap)) "Unused space on $Screen."
}

$screen = [Drawing.Rectangle]::new(0, 0, 1920, 1080)
$empty = [LandBar.ScreenLayout.Layout]::Plan($screen, @(), -1, 6, 96)
Assert-Plan ($empty.Length -eq 0) 'Empty screen should stay empty.'
$single = [LandBar.ScreenLayout.Layout]::Plan($screen, @([Drawing.Rectangle]::Empty), -1, 6, 96)
Assert-Plan ($single[0] -eq $screen) 'A single window should fill the work area.'

$left = [Drawing.Rectangle]::new(20, 40, 900, 700)
$right = [Drawing.Rectangle]::new(1000, 40, 900, 700)
foreach ($active in -1, 0, 1) {
    $pair = [LandBar.ScreenLayout.Layout]::Plan($screen, @($right, $left), $active, 6, 96)
    Assert-Tiling $screen $pair 2 6
    Assert-Plan ($pair[1].Left -lt $pair[0].Left) 'Left and right windows traded places.'
    if ($active -ge 0) {
        Assert-Plan ($pair[$active].Width -gt $pair[1 - $active].Width) 'The focused peer deserves more room.'
    } else {
        Assert-Plan ($pair[0].Width -eq $pair[1].Width) 'No preference for identical unfocused peers.'
    }
}
$portrait = [Drawing.Rectangle]::new(-1080, -420, 1080, 1920)
$stack = [LandBar.ScreenLayout.Layout]::Plan($portrait, @($screen, $screen), 0, 8, 120)
Assert-Plan ($stack[0].Width -eq $portrait.Width) 'Two wide windows should stack on a portrait monitor.'
Assert-Tiling $portrait $stack 2 8
$wide = [Drawing.Rectangle]::new(-5120, 0, 5120, 1440)
$columns = [LandBar.ScreenLayout.Layout]::Plan($wide, (@($screen) * 3), 1, 8, 120)
Assert-Plan ($columns[0].Height -eq 1440 -and $columns[1].Height -eq 1440) 'Expected three ultrawide columns.'

$chat = [Drawing.Rectangle]::new(30, 30, 410, 850)
$editor = [Drawing.Rectangle]::new(80, 50, 1440, 880)
$notes = [Drawing.Rectangle]::new(1450, 30, 410, 850)
$mixed = [LandBar.ScreenLayout.Layout]::Plan($screen, @($chat, $editor, $notes), 1, 6, 96)
Assert-Tiling $screen $mixed 3 6
Assert-Plan ($mixed[0].X -eq 0 -and $mixed[2].Right -eq $screen.Right -and
    $mixed[1].Width -gt 2 * $mixed[0].Width) 'Expected wide editor between narrow side windows.'
$scaled = [LandBar.ScreenLayout.Layout]::Plan($screen, @($chat, $editor), 1, 12, 192)
Assert-Plan ($scaled[0].Width -ge 640) 'A 2x display needs a larger readable width in pixels.'

$minimum = @([Drawing.Size]::new(1420, 950), [Drawing.Size]::new(300, 510), [Drawing.Size]::new(300, 510))
$constrained = [LandBar.ScreenLayout.Layout]::Plan($screen, (@($screen) * 3), 0, 6, 96, $minimum)
Assert-Tiling $screen $constrained 3 6
for ($i = 0; $i -lt 3; ++$i) {
    Assert-Plan ($constrained[$i].Width -ge $minimum[$i].Width -and
        $constrained[$i].Height -ge $minimum[$i].Height) 'Feasible minimum dimensions were lost.'
}
$tight = [Drawing.Rectangle]::new(0, 0, 1000, 600)
$exact = [LandBar.ScreenLayout.Layout]::Plan($tight, @($left, $right), 0, 6, 96,
    (@([Drawing.Size]::new(500, 470)) * 2))
Assert-Tiling $tight $exact 2 0
Assert-Plan ($exact[0].Width -eq 500) 'Shrink the gap before violating minimum sizes.'
$tiny = [Drawing.Rectangle]::new(-10, 5, 3, 3)
$pixels = [LandBar.ScreenLayout.Layout]::Plan($tiny, (@($screen) * 9), 0, 6, 96)
Assert-Tiling $tiny $pixels 9 0

$random = [System.Random]::new(3067)
foreach ($count in (1..20 + 31, 65)) {
    foreach ($gap in 0, 7) {
        $area = [Drawing.Rectangle]::new(-3127, -28, $random.Next(1100, 4000), $random.Next(900, 2300))
        [Drawing.Rectangle[]] $windows = foreach ($i in 1..$count) {
            [Drawing.Rectangle]::new($random.Next(-3500, 0), $random.Next(-90, 2000),
                $random.Next(200, 1600), $random.Next(200, 1200))
        }
        $focus = $random.Next(-1, $count)
        $plan = [LandBar.ScreenLayout.Layout]::Plan($area, $windows, $focus, $gap, 144)
        Assert-Tiling $area $plan $count $gap
        $repeat = [LandBar.ScreenLayout.Layout]::Plan($area, $windows, $focus, $gap, 144)
        $again = [LandBar.ScreenLayout.Layout]::Plan($area, $plan, $focus, $gap, 144)
        for ($i = 0; $i -lt $count; ++$i) {
            Assert-Plan ($repeat[$i] -eq $plan[$i]) 'The same inputs produced different allocations.'
            Assert-Plan ($again[$i] -eq $plan[$i]) 'Repeated clicks caused a tiled window to drift.'
        }
        if ($gap -eq 0) {
            # Every generated minimum fits on a balanced grid, regardless of assignment.
            $cols = [Math]::Ceiling([Math]::Sqrt($count))
            $rows = [Math]::Ceiling($count / $cols)
            [Drawing.Size[]] $limits = foreach ($i in 1..$count) {
                [Drawing.Size]::new($random.Next(1, [Math]::Floor($area.Width / $cols)),
                    $random.Next(1, [Math]::Floor($area.Height / $rows)))
            }
            $sized = [LandBar.ScreenLayout.Layout]::Plan($area, $windows, $focus, 0, 144, $limits)
            Assert-Tiling $area $sized $count 0
            for ($i = 0; $i -lt $count; ++$i) {
                Assert-Plan ($sized[$i].Width -ge $limits[$i].Width -and
                    $sized[$i].Height -ge $limits[$i].Height) "Lost a feasible minimum for window $i of $count."
            }
        }
    }
}
Write-Host 'Screen layout geometry checks passed.'

# --- LandBar screen-layout v1.1.0 workspace planning checks ---
function New-Display([int] $Index, [Drawing.Rectangle] $WorkArea, [int] $Dpi = 96, [int] $Gap = 6, [bool] $PrimaryFocus = $false) {
    $d = New-Object LandBar.ScreenLayout.DisplayArea
    $d.Index = $Index
    $d.WorkArea = $WorkArea
    $d.Dpi = $Dpi
    $d.Gap = $Gap
    $d.IsPrimaryFocus = $PrimaryFocus
    return $d
}

function New-Win(
    [int] $Id,
    [string] $AppKey,
    [LandBar.ScreenLayout.WindowRole] $Role,
    [Drawing.Rectangle] $Bounds,
    [int] $DisplayIndex = 0,
    [LandBar.ScreenLayout.ReferenceKind] $RefKind = [LandBar.ScreenLayout.ReferenceKind]::None,
    [bool] $IsWriting = $false,
    [bool] $IsFg = $false,
    [int] $ZOrder = 0,
    [double] $SecSince = 10.0,
    [int] $Affinity = 0,
    [double] $Pinned = 0.0,
    [Drawing.Size] $MinSize = ([Drawing.Size]::Empty)
) {
    $w = New-Object LandBar.ScreenLayout.WindowItem
    $w.Id = $Id
    $w.AppKey = $AppKey
    $w.Role = $Role
    $w.RefKind = $RefKind
    $w.IsWritingSurface = $IsWriting
    $w.DisplayIndex = $DisplayIndex
    $w.Bounds = $Bounds
    $w.Minimum = $MinSize
    $w.IsForeground = $IsFg
    $w.ZOrder = $ZOrder
    $w.SecondsSinceActive = $SecSince
    $w.SwitchAffinity = $Affinity
    $w.PinnedBoost = $Pinned
    return $w
}

function New-Pref([string] $Key, [int] $Side, [double] $Ratio, [double] $Confidence) {
    $p = New-Object LandBar.ScreenLayout.LayoutPreference
    $p.Key = $Key
    $p.PreferredSide = $Side
    $p.SplitRatio = $Ratio
    $p.Confidence = $Confidence
    return $p
}

function Assert-WorkspaceIdempotent(
    [LandBar.ScreenLayout.DisplayArea[]] $Displays,
    [LandBar.ScreenLayout.WindowItem[]] $Windows,
    [bool] $FocusMode,
    [bool] $AllowCross,
    [LandBar.ScreenLayout.LayoutPreference[]] $Prefs,
    [string] $Label
) {
    $p1 = [LandBar.ScreenLayout.Layout]::PlanWorkspace($Displays, $Windows, $FocusMode, $AllowCross, $Prefs)
    $nextWins = New-Object 'LandBar.ScreenLayout.WindowItem[]' $Windows.Length
    for ($i = 0; $i -lt $Windows.Length; ++$i) {
        $src = $Windows[$i]
        $nextWins[$i] = New-Win $src.Id $src.AppKey $src.Role $p1.TargetBounds[$i] $p1.TargetDisplay[$i] `
            $src.RefKind $src.IsWritingSurface $src.IsForeground $src.ZOrder $src.SecondsSinceActive `
            $src.SwitchAffinity $src.PinnedBoost $src.Minimum
    }
    $p2 = [LandBar.ScreenLayout.Layout]::PlanWorkspace($Displays, $nextWins, $FocusMode, $AllowCross, $Prefs)
    Assert-Plan ($p1.PrimaryScene -eq $p2.PrimaryScene) "$Label : scene drifted ($($p1.PrimaryScene) -> $($p2.PrimaryScene))."
    for ($i = 0; $i -lt $Windows.Length; ++$i) {
        if (-not $p1.StashMinimize[$i]) {
            Assert-Plan ($p1.TargetDisplay[$i] -eq $p2.TargetDisplay[$i]) "$Label : display drifted for window $i."
            Assert-Plan ($p1.TargetBounds[$i] -eq $p2.TargetBounds[$i]) "$Label : bounds drifted for window $i ($($p1.TargetBounds[$i]) -> $($p2.TargetBounds[$i]))."
        }
    }
    return $p1
}

$work1080 = [Drawing.Rectangle]::new(0, 0, 1920, 1080)
$workPort = [Drawing.Rectangle]::new(0, 0, 1080, 1920)
$work2nd  = [Drawing.Rectangle]::new(1920, 0, 1920, 1080)
$disp0 = New-Display 0 $work1080 96 6 $true
$disp1 = New-Display 1 $work2nd 96 6 $false
$dispPort = New-Display 0 $workPort 96 6 $true

# 1. Empty / null windows & missing displays validation
$emptyPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), @(), $true, $true, $null)
Assert-Plan ($emptyPlan.ArrangedCount -eq 0 -and $emptyPlan.StashedCount -eq 0 -and $emptyPlan.OverflowedCount -eq 0) 'Empty workspace should return zeros.'
Assert-Plan ($emptyPlan.TargetBounds.Length -eq 0 -and $emptyPlan.SceneLabel -eq '自适应平铺') 'Empty workspace metadata mismatch.'
$nullWinPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $null, $false, $false, $null)
Assert-Plan ($nullWinPlan.ArrangedCount -eq 0) 'Null windows should return empty plan.'
$threw = $false
try {
    [void][LandBar.ScreenLayout.Layout]::PlanWorkspace(@(), @(New-Win 1 'code' Primary $work1080), $true, $false, $null)
} catch [System.ArgumentException] {
    $threw = $true
}
Assert-Plan $threw 'Empty displays with non-empty windows must throw ArgumentException.'

# 2. SingleFocus
$singleWin = @(New-Win 1 'code' Primary ([Drawing.Rectangle]::new(100, 100, 900, 700)) 0 None $false $true 0 0)
$sfPlan = Assert-WorkspaceIdempotent @($disp0) $singleWin $true $false $null 'SingleFocus'
Assert-Plan ($sfPlan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::SingleFocus -and $sfPlan.SceneLabel -eq '专注单窗') 'SingleFocus label mismatch.'
Assert-Plan ($sfPlan.TargetBounds[0] -eq $work1080 -and $sfPlan.ArrangedCount -eq 1 -and $sfPlan.StashedCount -eq 0) 'SingleFocus should fill work area.'

# 3. AdaptiveGrid fallback
$gridWins = @(
    (New-Win 1 'a' General ([Drawing.Rectangle]::new(20, 20, 800, 600)) 0 None $false $true 0 5),
    (New-Win 2 'b' General ([Drawing.Rectangle]::new(1000, 20, 800, 600)) 0 None $false $false 1 15)
)
$agPlan = Assert-WorkspaceIdempotent @($disp0) $gridWins $true $false $null 'AdaptiveGrid'
Assert-Plan ($agPlan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::AdaptiveGrid -and $agPlan.SceneLabel -eq '自适应平铺') 'AdaptiveGrid fallback mismatch.'
Assert-Tiling $work1080 $agPlan.TargetBounds 2 6

# 4. DevDebugging: 2-pane (DevPreview & Console), 3-pane L-split, 3-pane portrait, 4-pane
$dev2 = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 10)
)
$d2Plan = Assert-WorkspaceIdempotent @($disp0) $dev2 $true $false $null 'DevDebugging 2-pane DevPreview'
Assert-Plan ($d2Plan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::DevDebugging -and $d2Plan.SceneLabel -eq '开发联调') 'DevDebugging label mismatch.'
Assert-Tiling $work1080 $d2Plan.TargetBounds 2 6
Assert-Plan ($d2Plan.TargetBounds[0].Left -lt $d2Plan.TargetBounds[1].Left) 'Maximized DevDebugging should default Primary left.'
Assert-Plan ([Math]::Abs($d2Plan.TargetBounds[0].Width - 1914 * 0.60) -le 2) 'DevDebugging 2-pane DevPreview should use 60/40.'

$dev2Con = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'wt' Console $work1080 0 None $false $false 1 10)
)
$d2ConPlan = Assert-WorkspaceIdempotent @($disp0) $dev2Con $true $false $null 'DevDebugging 2-pane Console'
Assert-Plan ($d2ConPlan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::DevDebugging) 'DevDebugging Console-only scene mismatch.'
Assert-Plan ([Math]::Abs($d2ConPlan.TargetBounds[0].Width - 1914 * 0.64) -le 2) 'DevDebugging Console-only should use 64/36.'

$dev3 = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 10),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 20)
)
$d3Plan = Assert-WorkspaceIdempotent @($disp0) $dev3 $true $false $null 'DevDebugging 3-pane'
Assert-Plan ($d3Plan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::DevDebugging) 'DevDebugging 3-pane scene mismatch.'
Assert-Tiling $work1080 $d3Plan.TargetBounds 3 6
Assert-Plan ($d3Plan.TargetBounds[0].Height -eq 1080 -and $d3Plan.TargetBounds[1].Top -lt $d3Plan.TargetBounds[2].Top) 'DevDebugging 3-pane L-split expected.'
Assert-Plan ([Math]::Abs($d3Plan.TargetBounds[0].Width - 1914 * 0.60) -le 2) 'DevDebugging 3-pane primary should be 60%.'
Assert-Plan ([Math]::Abs($d3Plan.TargetBounds[1].Height - 1074 * 0.65) -le 2) 'DevDebugging 3-pane top ref should be 65%.'

$dev3Port = Assert-WorkspaceIdempotent @($dispPort) $dev3 $true $false $null 'DevDebugging 3-pane portrait'
Assert-Tiling $workPort $dev3Port.TargetBounds 3 6
Assert-Plan ($dev3Port.TargetBounds[0].Width -eq 1080 -and $dev3Port.TargetBounds[1].Top -eq $dev3Port.TargetBounds[2].Top) 'DevDebugging portrait should stack primary over side-by-side.'
Assert-Plan ([Math]::Abs($dev3Port.TargetBounds[0].Height - 1914 * 0.56) -le 2) 'DevDebugging portrait primary height should be 56%.'
Assert-Plan ([Math]::Abs($dev3Port.TargetBounds[1].Width - 1074 * 0.60) -le 2) 'DevDebugging portrait bottom left should be 60%.'

$dev4 = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 10),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 15),
    (New-Win 4 'docs' Reference $work1080 0 GeneralWebOrDoc $false $false 3 20)
)
$d4Plan = Assert-WorkspaceIdempotent @($disp0) $dev4 $true $false $null 'DevDebugging 4-pane'
Assert-Plan ($d4Plan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::DevDebugging) 'DevDebugging 4-pane scene mismatch.'
Assert-Tiling $work1080 $d4Plan.TargetBounds 4 6
Assert-Plan ([Math]::Abs($d4Plan.TargetBounds[0].Width - 1914 * 0.52) -le 2) 'DevDebugging 4-pane primary should be 52%.'
Assert-Plan ($d4Plan.TargetBounds[2].Top -gt $d4Plan.TargetBounds[1].Top -and $d4Plan.TargetBounds[2].Top -gt $d4Plan.TargetBounds[3].Top) 'Console should sit at bottom in 4-pane.'

# 5. AiPairing: 2-pane, 3-pane landscape & portrait
$ai2 = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'claude' Reference $work1080 0 AiCompanion $false $false 1 10)
)
$ai2Plan = Assert-WorkspaceIdempotent @($disp0) $ai2 $true $false $null 'AiPairing 2-pane'
Assert-Plan ($ai2Plan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::AiPairing -and $ai2Plan.SceneLabel -eq 'AI 结对') 'AiPairing label mismatch.'
Assert-Tiling $work1080 $ai2Plan.TargetBounds 2 6
Assert-Plan ([Math]::Abs($ai2Plan.TargetBounds[0].Width - 1914 * 0.58) -le 2) 'AiPairing 2-pane should be 58/42.'

$ai3 = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'claude' Reference $work1080 0 AiCompanion $false $false 1 10),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 15)
)
$ai3Plan = Assert-WorkspaceIdempotent @($disp0) $ai3 $true $false $null 'AiPairing 3-pane'
Assert-Plan ($ai3Plan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::AiPairing) 'AiPairing 3-pane scene mismatch.'
Assert-Tiling $work1080 $ai3Plan.TargetBounds 3 6
Assert-Plan ([Math]::Abs($ai3Plan.TargetBounds[0].Width - 1914 * 0.58) -le 2) 'AiPairing 3-pane primary should be 58%.'
Assert-Plan ([Math]::Abs($ai3Plan.TargetBounds[1].Height - 1074 * 0.64) -le 2) 'AiPairing 3-pane AI top should be 64%.'

$ai3Port = Assert-WorkspaceIdempotent @($dispPort) $ai3 $true $false $null 'AiPairing 3-pane portrait'
Assert-Tiling $workPort $ai3Port.TargetBounds 3 6
Assert-Plan ($ai3Port.TargetBounds[0].Width -eq 1080 -and $ai3Port.TargetBounds[1].Width -eq 1080 -and $ai3Port.TargetBounds[2].Width -eq 1080) 'AiPairing portrait should stack all 3 vertically.'

# 6. LiteratureWriting: landscape & portrait, including General IsWritingSurface
$lit = @(
    (New-Win 1 'word' General $work1080 0 None $true $true 0 0),
    (New-Win 2 'zotero' Reference $work1080 0 PaperOrReading $false $false 1 10)
)
$litPlan = Assert-WorkspaceIdempotent @($disp0) $lit $true $false $null 'LiteratureWriting landscape'
Assert-Plan ($litPlan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::LiteratureWriting -and $litPlan.SceneLabel -eq '文献写作') 'LiteratureWriting label mismatch.'
Assert-Tiling $work1080 $litPlan.TargetBounds 2 6
Assert-Plan ([Math]::Abs($litPlan.TargetBounds[0].Width - 1914 * 0.52) -le 2) 'LiteratureWriting writing pane should be 52%.'

$litPort = Assert-WorkspaceIdempotent @($dispPort) $lit $true $false $null 'LiteratureWriting portrait'
Assert-Tiling $workPort $litPort.TargetBounds 2 6
Assert-Plan ($litPort.TargetBounds[0].Width -eq 1080 -and $litPort.TargetBounds[1].Width -eq 1080) 'LiteratureWriting portrait should stack vertically.'
Assert-Plan ([Math]::Abs($litPort.TargetBounds[0].Height - 1914 * 0.52) -le 2) 'LiteratureWriting portrait writing height should be 52%.'

# 7. SidecarChat: maximized IM -> 360-420 DIP rail on right, DPI scaling, and preserved left IM
$chatPair = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'wechat' SidecarIM $work1080 0 None $false $false 1 10)
)
$chatPlan = Assert-WorkspaceIdempotent @($disp0) $chatPair $true $false $null 'SidecarChat 96dpi'
Assert-Plan ($chatPlan.PrimaryScene -eq [LandBar.ScreenLayout.SceneKind]::SidecarChat -and $chatPlan.SceneLabel -eq '边聊边改') 'SidecarChat label mismatch.'
Assert-Tiling $work1080 $chatPlan.TargetBounds 2 6
Assert-Plan ($chatPlan.TargetBounds[1].Left -gt $chatPlan.TargetBounds[0].Left) 'Maximized SidecarChat should place IM on right.'
Assert-Plan ($chatPlan.TargetBounds[1].Width -ge 360 -and $chatPlan.TargetBounds[1].Width -le 420) "IM rail width should be 360-420 DIP at 96 DPI (got $($chatPlan.TargetBounds[1].Width))."
Assert-Plan ($chatPlan.TargetBounds[0].Width -ge [Math]::Floor(1920 * 0.64)) 'Primary should fill remaining width >= 64%.'

$disp144 = New-Display 0 $work1080 144 9 $true
$chat144 = Assert-WorkspaceIdempotent @($disp144) $chatPair $true $false $null 'SidecarChat 144dpi'
$dipW = $chat144.TargetBounds[1].Width * 96.0 / 144.0
Assert-Plan ($dipW -ge 360 -and $dipW -le 420) "IM rail should stay 360-420 DIP at 144 DPI (got $dipW)."

$chatLeft = @(
    (New-Win 1 'code' Primary ([Drawing.Rectangle]::new(600, 50, 1200, 900)) 0 None $false $true 0 0),
    (New-Win 2 'wechat' SidecarIM ([Drawing.Rectangle]::new(20, 50, 400, 900)) 0 None $false $false 1 10)
)
$chatLeftPlan = Assert-WorkspaceIdempotent @($disp0) $chatLeft $true $false $null 'SidecarChat preserved left'
Assert-Plan ($chatLeftPlan.TargetBounds[1].Left -lt $chatLeftPlan.TargetBounds[0].Left) 'Separated IM on left should stay on left.'

# 8. Orientation rule: overlapping defaults left-primary; separated preserves order
$overlapDev = @(
    (New-Win 1 'code' Primary ([Drawing.Rectangle]::new(400, 100, 900, 800)) 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference ([Drawing.Rectangle]::new(420, 120, 900, 800)) 0 DevPreview $false $false 1 10)
)
$ovPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $overlapDev, $true, $false, $null)
Assert-Plan ($ovPlan.TargetBounds[0].Left -lt $ovPlan.TargetBounds[1].Left) 'Overlapping pair should default primary left.'

$sepDev = @(
    (New-Win 1 'code' Primary ([Drawing.Rectangle]::new(1000, 100, 850, 800)) 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference ([Drawing.Rectangle]::new(50, 100, 850, 800)) 0 DevPreview $false $false 1 10)
)
$sepPlan = Assert-WorkspaceIdempotent @($disp0) $sepDev $true $false $null 'Separated order preserved'
Assert-Plan ($sepPlan.TargetBounds[1].Left -lt $sepPlan.TargetBounds[0].Left) 'Separated right-primary pair should preserve right order.'

# 9. Focus mode stashing, ambient exceptions, cap=4, sole-display fallback, and focusMode=false
$focusMix = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 20),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 40),
    (New-Win 4 'docs' Reference $work1080 0 GeneralWebOrDoc $false $false 3 60),
    (New-Win 5 'extra' Reference $work1080 0 GeneralWebOrDoc $false $false 4 90),
    (New-Win 6 'spotify' AmbientUtility ([Drawing.Rectangle]::new(100, 100, 600, 400)) 0 None $false $false 5 5),
    (New-Win 7 'pinned_util' AmbientUtility $work1080 0 None $false $false 6 5 0 0.65)
)
$fmPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $focusMix, $true, $false, $null)
Assert-Plan ($fmPlan.StashMinimize[5] -eq $true) 'Non-foreground AmbientUtility (<0.6 pinned) must be stashed.'
Assert-Plan ($fmPlan.TargetBounds[5] -eq $focusMix[5].Bounds -and $fmPlan.TargetDisplay[5] -eq 0) 'Stashed window keeps original bounds/display.'
Assert-Plan ($fmPlan.ArrangedCount -eq 4 -and $fmPlan.StashedCount -eq 3) "Expected 4 arranged / 3 stashed (got $($fmPlan.ArrangedCount)/$($fmPlan.StashedCount))."

# Foreground ambient NOT stashed; pinned >= 0.6 ambient NOT stashed
$fgAmbient = @(
    (New-Win 1 'spotify' AmbientUtility $work1080 0 None $false $true 0 0),
    (New-Win 2 'clock' AmbientUtility $work1080 0 None $false $false 1 10 0 0.60)
)
$fgaPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $fgAmbient, $true, $false, $null)
Assert-Plan ($fgaPlan.StashMinimize[0] -eq $false -and $fgaPlan.StashMinimize[1] -eq $false) 'Foreground and >=0.6 pinned AmbientUtility must not be stashed.'

# Sole non-empty display where all score < 32 fallback keeps 1-2 windows
$staleWins = @(
    (New-Win 1 'a' General $work1080 0 None $false $false 2 1000),
    (New-Win 2 'b' General $work1080 0 None $false $false 3 1200),
    (New-Win 3 'c' General $work1080 0 None $false $false 4 1500)
)
$stalePlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $staleWins, $true, $false, $null)
Assert-Plan ($stalePlan.ArrangedCount -ge 1 -and $stalePlan.ArrangedCount -le 2) 'Sole-display low-score fallback should keep 1-2 windows.'

# focusMode = $false keeps ALL un-stashed
$noFocusPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $focusMix, $false, $false, $null)
Assert-Plan ($noFocusPlan.StashedCount -eq 0 -and $noFocusPlan.ArrangedCount -eq $focusMix.Length) 'focusMode=false must not stash any window.'

# 10. Cross-screen overflow: idle secondary, SidecarIM-only secondary (idempotent!), busy secondary, disabled
$crowd4Im = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 10),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 20),
    (New-Win 4 'wechat' SidecarIM $work1080 0 None $false $false 3 30)
)
$ovMulti = Assert-WorkspaceIdempotent @($disp0, $disp1) $crowd4Im $true $true $null 'Cross-screen overflow 4+IM'
Assert-Plan ($ovMulti.OverflowedCount -ge 1 -and $ovMulti.OverflowedCount -le 2) "Expected 1-2 overflowed windows (got $($ovMulti.OverflowedCount))."
Assert-Plan ($ovMulti.TargetDisplay[0] -eq 0) 'Primary must stay on focus display during overflow.'

$ovDisabled = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0, $disp1), $crowd4Im, $true, $false, $null)
Assert-Plan ($ovDisabled.OverflowedCount -eq 0) 'allowCrossScreen=false must not overflow.'

$crowd3WithBusy = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 10),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 20),
    (New-Win 4 'reader' Reference $work2nd 1 PaperOrReading $false $false 3 15)
)
$ovBusy = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0, $disp1), $crowd3WithBusy, $true, $true, $null)
Assert-Plan ($ovBusy.OverflowedCount -eq 0) 'Must not overflow onto a busy secondary display.'

# Non-focus overflow only when >= 5 on one display and 0 on another
$nf5 = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0),
    (New-Win 2 'a' Reference $work1080 0 DevPreview $false $false 1 10),
    (New-Win 3 'b' Console $work1080 0 None $false $false 2 20),
    (New-Win 4 'c' Reference $work1080 0 GeneralWebOrDoc $false $false 3 30),
    (New-Win 5 'd' General $work1080 0 None $false $false 4 40)
)
$nfOv = Assert-WorkspaceIdempotent @($disp0, $disp1) $nf5 $false $true $null 'Non-focus overflow >=5'
Assert-Plan ($nfOv.OverflowedCount -ge 1 -and $nfOv.OverflowedCount -le 2) 'Non-focus mode with >=5 windows and empty screen should overflow 1-2.'

# 11. Preferences: app:, reversed app:, im:, role:, precedence, and low confidence ignored
$prefsDirect = @(
    (New-Pref 'app:code|chrome' 1 0.70 0.80),
    (New-Pref 'role:Primary|Reference' -1 0.55 0.90)
)
$pDirect = Assert-WorkspaceIdempotent @($disp0) $dev2 $true $false $prefsDirect 'Pref direct app'
Assert-Plan ($pDirect.TargetBounds[0].Left -gt $pDirect.TargetBounds[1].Left) 'app:code|chrome side=1 should put code right (overriding role:).'
Assert-Plan ([Math]::Abs($pDirect.TargetBounds[0].Width - 1914 * 0.70) -le 2) 'app:code|chrome ratio=0.70 mismatch.'

$prefsRev = @((New-Pref 'app:chrome|code' -1 0.35 0.85))
$pRev = Assert-WorkspaceIdempotent @($disp0) $dev2 $true $false $prefsRev 'Pref reversed app'
Assert-Plan ($pRev.TargetBounds[1].Left -lt $pRev.TargetBounds[0].Left) 'Reversed app:chrome|code side=-1 should put chrome left.'
Assert-Plan ([Math]::Abs($pRev.TargetBounds[1].Width - 1914 * 0.35) -le 2) 'Reversed app:chrome|code ratio=0.35 should give chrome 35%.'

$prefsIm = @((New-Pref 'im:wechat' -1 0.25 0.75))
$pIm = Assert-WorkspaceIdempotent @($disp0) $chatPair $true $false $prefsIm 'Pref im left'
Assert-Plan ($pIm.TargetBounds[1].Left -lt $pIm.TargetBounds[0].Left) 'im:wechat side=-1 should put IM on left edge.'
Assert-Plan ([Math]::Abs($pIm.TargetBounds[1].Width - 1920 * 0.25) -le 2) 'im:wechat ratio=0.25 should set IM rail width to 25%.'

$prefsRole = @((New-Pref 'role:Primary|Reference' 1 0.52 0.70))
$pRole = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $dev2, $true, $false, $prefsRole)
Assert-Plan ($pRole.TargetBounds[0].Left -gt $pRole.TargetBounds[1].Left) 'role:Primary|Reference side=1 should put Primary right.'
Assert-Plan ([Math]::Abs($pRole.TargetBounds[0].Width - 1914 * 0.52) -le 2) 'role:Primary|Reference ratio=0.52 mismatch.'

$prefsLowConf = @((New-Pref 'app:code|chrome' 1 0.30 0.49))
$pLow = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $dev2, $true, $false, $prefsLowConf)
Assert-Plan ($pLow.TargetBounds[0].Left -lt $pLow.TargetBounds[1].Left) 'Preference with confidence < 0.50 must be ignored.'
Assert-Plan ([Math]::Abs($pLow.TargetBounds[0].Width - 1914 * 0.60) -le 2) 'Ignored preference must fall back to default ratio.'

# 12. Infeasible minimum sizes do not throw or produce zero-size bounds
$minConflict = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 0 0 0 ([Drawing.Size]::new(1400, 900))),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 10 0 0 ([Drawing.Size]::new(1200, 900)))
)
$mcPlan = [LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0), $minConflict, $true, $false, $null)
Assert-Tiling $work1080 $mcPlan.TargetBounds 2 0

# 13. Cold-start (SecondsSinceActive = -1) ZOrder scoring & performance < 15 ms (warm)
$perfWins = @(
    (New-Win 1 'code' Primary $work1080 0 None $false $true 0 -1 2 0.2),
    (New-Win 2 'chrome' Reference $work1080 0 DevPreview $false $false 1 -1 1 0),
    (New-Win 3 'wt' Console $work1080 0 None $false $false 2 -1 0 0),
    (New-Win 4 'wechat' SidecarIM $work1080 0 None $false $false 3 -1 0 0),
    (New-Win 5 'claude' Reference $work1080 0 AiCompanion $false $false 4 -1 0 0),
    (New-Win 6 'zotero' Reference $work2nd 1 PaperOrReading $false $false 5 -1 0 0),
    (New-Win 7 'word' General $work2nd 1 None $true $false 6 -1 0 0),
    (New-Win 8 'music' AmbientUtility $work2nd 1 None $false $false 7 -1 0 0),
    (New-Win 9 'calc' AmbientUtility $work1080 0 None $false $false 8 -1 0 0),
    (New-Win 10 'docs' Reference $work1080 0 GeneralWebOrDoc $false $false 9 -1 0 0)
)
$perfPrefs = @(
    (New-Pref 'app:code|chrome' -1 0.60 0.9),
    (New-Pref 'im:wechat' 1 0.21 0.8)
)
[void][LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0, $disp1), $perfWins, $true, $true, $perfPrefs)
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$iters = 20
for ($i = 0; $i -lt $iters; ++$i) {
    [void][LandBar.ScreenLayout.Layout]::PlanWorkspace(@($disp0, $disp1), $perfWins, $true, $true, $perfPrefs)
}
$sw.Stop()
$avgMs = $sw.Elapsed.TotalMilliseconds / $iters
Assert-Plan ($avgMs -lt 15.0) "PlanWorkspace too slow: avg $([Math]::Round($avgMs, 2)) ms (limit 15 ms)."

Write-Host ("Smart workspace layout checks passed (avg {0:F2} ms)." -f $avgMs)
