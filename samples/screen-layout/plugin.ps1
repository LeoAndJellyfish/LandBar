#requires -Version 5.1
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$reader = [IO.StreamReader]::new([Console]::OpenStandardInput(), $utf8, $false)
$writer = [IO.StreamWriter]::new([Console]::OpenStandardOutput(), $utf8)
$writer.AutoFlush = $true
$arranger = $null
$hasSmart = $false
$lastStatus = '优先前台窗口，保留最小化状态'

# A single static frame doubles as the optional compact shortcut and the tab icon.
function New-LayoutIcon([int]$Size, [string]$ActionId = '', [string]$Tooltip = '') {
    $icon = @{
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
    if ($ActionId) { $icon.actionId = $ActionId }
    if ($Tooltip) { $icon.text = $Tooltip }
    return $icon
}

function Send-LayoutTab([string]$Status) {
    $script:lastStatus = $Status
    $buttons = @(
        @{ type = 'button'; actionId = 'arrange'; text = '智能排布'; align = 'stretch'; height = 40; color = '#C4E9D3' }
    )
    if ($arranger.CanUndo) {
        $buttons[0].width = if ($hasSmart) { 194 } else { 186 }
        $buttons += @{ type = 'button'; actionId = 'undo'; text = '撤销排布'; width = 112; height = 40 }
    }
    $action = if ($buttons.Count -eq 1) { $buttons[0] } else {
        @{ type = 'row'; children = $buttons; spacing = 10; align = 'stretch' }
    }
    $header = @{ type = 'row'; align = 'stretch'; spacing = 12; height = 52; children = @(
        (New-LayoutIcon 36),
        @{ type = 'column'; spacing = 3; children = @(
            @{ type = 'text'; text = '按屏幕平铺'; fontSize = 17; weight = 'semibold' },
            @{ type = 'text'; text = $Status; color = '#B8B8C4'; fontSize = 14 }
        )}
    )}
    if (-not $hasSmart) {
        $root = @{
            type = 'column'; width = 332; height = 132; padding = 12; spacing = 12
            children = @($header, $action)
        }
    }
    else {
        $options = @(
            @{
                type = 'button'; actionId = 'mode'; width = 100; height = 34; fontSize = 12
                text = if ($arranger.FocusMode) { '模式：聚焦' } else { '模式：全铺' }
                color = if ($arranger.FocusMode) { '#C4E9D3' } else { '#E4E6EC' }
            }
        )
        if ($arranger.MonitorCount -gt 1) {
            $options += @{
                type = 'button'; actionId = 'cross'; width = 100; height = 34; fontSize = 12
                text = if ($arranger.CrossScreen) { '跨屏：开' } else { '跨屏：关' }
                color = if ($arranger.CrossScreen) { '#C4E9D3' } else { '#B8B8C4' }
            }
        }
        if ($arranger.HasLearnedPreferences) {
            $options += @{
                type = 'button'; actionId = 'reset'; width = 100; height = 34; fontSize = 12
                text = '重置习惯'; color = '#E4E6EC'
            }
        }
        $root = @{
            type = 'column'; width = 340; height = 176; padding = 12; spacing = 10
            children = @(
                $header,
                @{ type = 'row'; align = 'stretch'; spacing = 6; height = 34; children = $options },
                $action
            )
        }
    }
    $view = @{
        type = 'view'; id = 'layout'; title = '屏幕分布'; slot = 'activity.tab'
        root = $root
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
            $hasSmart = $null -ne $arranger.PSObject.Properties['FocusMode']
            $supportsWidgetActions = $null -ne $message.PSObject.Properties['features'] -and ($message.features -contains 'widgetActions')
            $writer.WriteLine('{"type":"hello","protocolVersion":1}')
            if ($hasSmart) { Send-LayoutTab '自动识别场景并聚焦核心窗口' }
            else { Send-LayoutTab '优先前台窗口，保留最小化状态' }
            $shortcutRoot = if ($supportsWidgetActions) {
                New-LayoutIcon 24 'arrange' '屏幕分布 · 点击立即智能排布'
            } else {
                New-LayoutIcon 24
            }
            $widget = @{
                type = 'view'; id = 'shortcut'; title = '屏幕分布'; slot = 'idle.widget'
                placement = @{ defaultSide = 'right'; allowedSides = @('left', 'right') }
                root = $shortcutRoot
            }
            $writer.WriteLine(($widget | ConvertTo-Json -Depth 8 -Compress))
        }
        elseif ($null -ne $arranger -and $message.type -eq 'context' -and $message.slot -eq 'activity.tab') {
            Send-LayoutTab $lastStatus
        }
        elseif ($null -ne $arranger -and $message.type -eq 'viewAction' -and ($message.viewId -eq 'layout' -or $message.viewId -eq 'shortcut')) {
            try {
                if ($message.actionId -eq 'arrange') { Send-LayoutTab ($arranger.Arrange()) }
                elseif ($message.actionId -eq 'undo' -and $arranger.CanUndo) { Send-LayoutTab ($arranger.Undo()) }
                elseif ($hasSmart -and $message.actionId -eq 'mode') { Send-LayoutTab ($arranger.ToggleMode()) }
                elseif ($hasSmart -and $message.actionId -eq 'cross') { Send-LayoutTab ($arranger.ToggleCrossScreen()) }
                elseif ($hasSmart -and $message.actionId -eq 'reset') { Send-LayoutTab ($arranger.ResetPreferences()) }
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
