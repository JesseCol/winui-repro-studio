param(
    [string[]] $Paths = @(
        "$PSScriptRoot\stock-2.5.1-run1.jsonl",
        "$PSScriptRoot\stock-2.3.1-run1.jsonl"
    )
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

foreach ($path in $Paths) {
    $rows = @(Get-Content -LiteralPath $path | ConvertFrom-Json)
    $failures = @($rows | Where-Object kind -eq 'failure')
    if ($failures.Count) { throw ($failures | ConvertTo-Json -Depth 5) }
    $complete = @($rows | Where-Object kind -eq 'complete')
    if ($complete.Count -ne 1 -or $complete[0].cases -ne 22) {
        throw "Incomplete run: $path"
    }
    $snapshots = @($rows | Where-Object kind -eq 'snapshot')
    $script:checks = 0

    function Assert-Equal($actual, $expected, [string] $message) {
        $script:checks++
        if ($actual -ne $expected) {
            throw "$message -- expected $expected; got $actual"
        }
    }
    function Snapshot([string] $name, [string] $action, [string] $timing = 'settled') {
        $matches = @($snapshots | Where-Object {
            $_.name -eq $name -and $_.action -eq $action -and $_.timing -eq $timing
        })
        if ($matches.Count -ne 1) { throw "Expected one snapshot: $name/$action/$timing" }
        return $matches[0]
    }

    foreach ($axis in @('width', 'height')) {
        foreach ($kind in @('minimum', 'maximum')) {
            $limit = if ($kind -eq 'minimum') { 700 } else { 300 }
            $name = "$axis-minimized-$kind"
            $changed = Snapshot $name "set-$kind-$limit" 'immediate'
            Assert-Equal $changed.state 'Minimized' "$name stays minimized"
            Assert-Equal $changed.iconic $true "$name IsIconic"
            Assert-Equal $changed.normal.width 500 "$name retains normal width"
            Assert-Equal $changed.normal.height 400 "$name retains normal height"
            $restored = Snapshot $name 'restore'
            Assert-Equal $restored.state 'Restored' "$name restores"
            Assert-Equal $restored.outer.$axis $limit "$name restored constrained axis"
            $other = if ($axis -eq 'width') { 'height' } else { 'width' }
            $otherSize = if ($other -eq 'width') { 500 } else { 400 }
            Assert-Equal $restored.outer.$other $otherSize "$name preserves other axis"

            $name = "$axis-restored-$kind"
            $changed = Snapshot $name "set-$kind-$limit" 'immediate'
            Assert-Equal $changed.outer.$axis $limit "$name immediate resize"
            $relaxed = Snapshot $name $(if ($kind -eq 'minimum') { 'relax-minimum-200' } else { 'relax-maximum-900' })
            Assert-Equal $relaxed.outer.$axis $limit "$name relax preserves size"
            $cleared = Snapshot $name "clear-$kind"
            Assert-Equal $cleared.outer.$axis $limit "$name clear preserves size"
        }
        foreach ($when in @('before', 'while')) {
            $name = "$axis-maximum-$when-maximized"
            $action = if ($when -eq 'before') { 'maximize' } else { 'set-maximum-300' }
            $changed = Snapshot $name $action
            Assert-Equal $changed.state 'Maximized' "$name state"
            Assert-Equal $changed.zoomed $true "$name IsZoomed"
            Assert-Equal $changed.outer.$axis 300 "$name live maximum"
            $normalSize = if ($when -eq 'before') { 300 } elseif ($axis -eq 'width') { 500 } else { 400 }
            Assert-Equal $changed.normal.$axis $normalSize "$name saved normal size"
            $restored = Snapshot $name 'restore'
            Assert-Equal $restored.outer.$axis 300 "$name restored size"
        }
    }

    $s = Snapshot 'minimized-both-minima' 'restore'
    Assert-Equal $s.outer.width 700 'Both minima width'
    Assert-Equal $s.outer.height 600 'Both minima height'
    $s = Snapshot 'minimized-clear-before-restore' 'restore'
    Assert-Equal $s.outer.width 500 'Clearing while minimized preserves original restore width'
    foreach ($order in @('min-first', 'max-first')) {
        foreach ($action in @('repeat-max-width-300', 'resize-500-400')) {
            $s = Snapshot "conflict-$order" $action
            Assert-Equal $s.outer.width 700 "Minimum wins $order/$action"
            Assert-Equal $s.minWidth 700 "Stored minimum $order/$action"
            Assert-Equal $s.maxWidth 300 "Stored maximum $order/$action"
        }
    }
    foreach ($action in @('resize-900-400', 'resize-400-400')) {
        $s = Snapshot 'equal-width-limits' $action
        Assert-Equal $s.outer.width 600 "Equal limits $action"
    }
    $s = Snapshot 'zero-presenter-maximum' 'resize-700-600'
    Assert-Equal $s.outer.width 700 'Zero presenter width maximum is unset'
    Assert-Equal $s.outer.height 600 'Zero presenter height maximum is unset'
    $s = Snapshot 'minimum-while-maximized' 'min-width-700'
    Assert-Equal $s.normal.width 500 'Minimum while maximized leaves restore bounds unchanged'
    $s = Snapshot 'minimum-while-maximized' 'restore'
    Assert-Equal $s.outer.width 700 'Minimum while maximized applies on restore'
    $s = Snapshot 'maximum-clear-while-maximized' 'clear-max-width'
    Assert-Equal $s.outer.width 300 'Clearing maximum does not expand maximized window'
    $s = Snapshot 'maximum-clear-while-maximized' 'restore'
    Assert-Equal $s.outer.width 500 'Clearing before restore preserves original width'
    $s = Snapshot 'resize-disabled' 'min-width-700'
    Assert-Equal $s.outer.width 700 'IsResizable=false still permits constraint resize'
    $s = Snapshot 'resize-disabled' 'app-resize-400-400'
    Assert-Equal $s.outer.width 700 'IsResizable=false AppWindow.Resize respects constraint'
    foreach ($action in @('resize-client-200-300', 'native-resize-400-400')) {
        $s = Snapshot 'client-and-native-resize' $action
        Assert-Equal $s.outer.width 700 "$action respects minimum"
    }

    foreach ($s in $snapshots | Where-Object timing -eq 'immediate') {
        $later = Snapshot $s.name $s.action
        Assert-Equal $s.state $later.state "$($s.name)/$($s.action) immediate vs settled state"
        foreach ($axis in @('width', 'height')) {
            Assert-Equal $s.outer.$axis $later.outer.$axis "$($s.name)/$($s.action) immediate vs settled outer $axis"
            Assert-Equal $s.normal.$axis $later.normal.$axis "$($s.name)/$($s.action) immediate vs settled normal $axis"
        }
    }
    $environment = $rows | Where-Object kind -eq 'environment'
    "$([System.IO.Path]::GetFileName($path)): 22 cases, $($snapshots.Count) snapshots, $script:checks assertions passed."
    "OS: $($environment.os); architecture: $($environment.architecture); measured DPI: $(($snapshots.dpi | Sort-Object -Unique) -join ', ')."
    "Experimental Window sizing properties available: $(($environment.windowProperties | ConvertTo-Json -Compress))."
}
