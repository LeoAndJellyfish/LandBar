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
