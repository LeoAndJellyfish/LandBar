#requires -Version 5.1
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$reader = [IO.StreamReader]::new([Console]::OpenStandardInput(), $utf8, $false)
$writer = [IO.StreamWriter]::new([Console]::OpenStandardOutput(), $utf8)
$writer.AutoFlush = $true
$arranger = $null

# A single static frame doubles as the optional compact shortcut and the tab icon.
function New-LayoutIcon([int]$Size) {
    return @{
        type = 'sprite'; width = $Size; height = $Size; pixelWidth = 16; pixelHeight = 16
        palette = @('#00000000', '#BEDDC9', '#779084', '#95B4A3')
        frames = @((
            '0000000000000000' +
            '0011111100333300' +
            ('0111111110333330' * 5) +
            '0111111110000000' +
            '0111111110000000' +
            ('0111111110222220' * 5) +
            '0011111100222200' +
            '0000000000000000'
        ))
    }
}

function Send-LayoutTab([string]$Status) {
    $buttons = @(
        @{ type = 'button'; actionId = 'arrange'; text = '智能排布'; align = 'stretch'; height = 40; color = '#C4E9D3' }
    )
    if ($arranger.CanUndo) {
        $buttons[0].width = 186
        $buttons += @{ type = 'button'; actionId = 'undo'; text = '撤销排布'; width = 112; height = 40 }
    }
    $action = if ($buttons.Count -eq 1) { $buttons[0] } else {
        @{ type = 'row'; children = $buttons; spacing = 10; align = 'stretch' }
    }
    $view = @{
        type = 'view'; id = 'layout'; title = '屏幕分布'; slot = 'activity.tab'
        root = @{
            type = 'column'; width = 332; height = 132; padding = 12; spacing = 12
            children = @(
                @{ type = 'row'; align = 'stretch'; spacing = 12; height = 52; children = @(
                    (New-LayoutIcon 36),
                    @{ type = 'column'; spacing = 3; children = @(
                        @{ type = 'text'; text = '按屏幕平铺'; fontSize = 17; weight = 'semibold' },
                        @{ type = 'text'; text = $Status; color = '#B8B8C4'; fontSize = 14 }
                    )}
                )},
                $action
            )
        }
    }
    $writer.WriteLine(($view | ConvertTo-Json -Depth 12 -Compress))
}

try {
    while ($null -ne ($line = $reader.ReadLine())) {
        $message = $line | ConvertFrom-Json
        if ($message.type -eq 'shutdown') { break }
        if ($message.type -eq 'hello' -and $null -eq $arranger) {
            if ($message.protocolVersion -ne 1) { throw 'Unsupported protocol version.' }
            $source = foreach ($name in 'Layout.cs', 'Windows.cs') {
                [IO.File]::ReadAllText((Join-Path $PSScriptRoot $name), $utf8)
            }
            Add-Type -TypeDefinition ($source -join [Environment]::NewLine) -ReferencedAssemblies System.Drawing
            $arranger = [LandBar.ScreenLayout.WindowArranger]::new()
            $writer.WriteLine('{"type":"hello","protocolVersion":1}')
            Send-LayoutTab '优先前台窗口，保留最小化状态'
            $widget = @{
                type = 'view'; id = 'shortcut'; title = '屏幕分布'; slot = 'idle.widget'
                placement = @{ defaultSide = 'right'; allowedSides = @('left', 'right') }
                root = (New-LayoutIcon 24)
            }
            $writer.WriteLine(($widget | ConvertTo-Json -Depth 8 -Compress))
        }
        elseif ($null -ne $arranger -and $message.type -eq 'viewAction' -and $message.viewId -eq 'layout') {
            try {
                if ($message.actionId -eq 'arrange') { Send-LayoutTab ($arranger.Arrange()) }
                elseif ($message.actionId -eq 'undo' -and $arranger.CanUndo) { Send-LayoutTab ($arranger.Undo()) }
            }
            catch { Send-LayoutTab '操作失败，请重试' }
        }
    }
}
finally {
    if ($null -ne $arranger) { $arranger.Dispose() }
    $writer.Dispose()
    $reader.Dispose()
}
