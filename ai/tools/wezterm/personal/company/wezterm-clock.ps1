# Relaxing clock pane for WezTerm: clock above a full Japanese-garden night scene (moon, stars, clouds, birds,
# mountains, pagoda, stone lantern, a sakura-style bonsai on a pot, grass and falling petals).
# The scene is complete from the first frame. For smooth motion the static layers are built once and cached, each frame
# only adds the moving layers (twinkling stars, clouds, birds, petals, lantern glow, clock) and only the cells that
# changed since the previous frame are written (~12 fps, no flicker).
$ErrorActionPreference = 'SilentlyContinue'
$esc = [char]27
# Without this the console encodes output with the OEM code page: block characters survive but "Ệ" becomes "?".
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$inv = [Globalization.CultureInfo]::InvariantCulture
$TreeSeconds = 600      # a new bonsai shape every 10 minutes
$FrameMs = 80           # ~12 frames per second

$font = @{
    '0' = @('███', '█ █', '█ █', '█ █', '███')
    '1' = @(' █ ', '██ ', ' █ ', ' █ ', '███')
    '2' = @('███', '  █', '███', '█  ', '███')
    '3' = @('███', '  █', '███', '  █', '███')
    '4' = @('█ █', '█ █', '███', '  █', '  █')
    '5' = @('███', '█  ', '███', '  █', '███')
    '6' = @('███', '█  ', '███', '█ █', '███')
    '7' = @('███', '  █', '  █', '  █', '  █')
    '8' = @('███', '█ █', '███', '█ █', '███')
    '9' = @('███', '█ █', '███', '  █', '███')
    ':' = @(' ', '█', ' ', '█', ' ')
    ' ' = @(' ', ' ', ' ', ' ', ' ')
}

$moon = @(' _.-.', '/ .-''', '\ ''-.', ' ''-''')
$cloudA = @('  .-~~-.  ', ' (______) ')
$cloudB = @(' .--. ', '(____)')
$pagoda = @(
    '      ^      ',
    '     /_\     ',
    '    /___\    ',
    '     |#|     ',
    '   _/___\_   ',
    '  /_______\  ',
    '    | [] |   ',
    '  __|____|__ ')
$lantern = @('   _   ', '  /_\  ', ' |[#]| ', '  |_|  ', ' _/_\_ ')
# Bonsai drawn by hand after the reference picture (cbonsai style). Each row is a list of (column, text); column 0 is
# 8 columns left of the tray, so the trunk meets the tray tuft at columns 21-25. '&' leaves are coloured per cell
# (green on the left/top, red-orange on the right/centre, a few swapped by the seed); trunk characters are orange.
$bonsaiRows = @(
    @(@(20, '&')),
    @(@(15, '&'), @(18, '&&&&&&')),
    @(@(17, '&&& &|\&&')),
    @(@(17, '&&&&&&')),
    @(@(17, '&&&&&\& &'), @(34, '&'), @(36, '&')),
    @(@(15, '&&&&&&&&|\ /|&&&&&&')),
    @(@(21, '/&\|/ _&&&\&  &')),
    @(@(23, '\/~|&&&_&_/')),
    @(@(25, '/||& & & &&  &&')),
    @(@(24, '\/|\   &  &&/&&&')),
    @(@(0, '&&& &'), @(29, '|//&/ /& /&& &&&&')),
    @(@(1, '&& /&&'), @(23, '|/~& &_&&  &&&&&&&')),
    @(@(1, '&  \&&&'), @(22, '/|/  &  &    &')),
    @(@(3, '&&\_'), @(20, '\/~')),
    @(@(2, '&&&&|_\|'), @(20, '\_')),
    @(@(13, '\_|_|_\\_\_/~\')),
    @(@(3, '& &  &'), @(13, '\'), @(16, '\\___\_~\/~')),
    @(@(0, '&&&  &&&&&'), @(16, '\'), @(22, '///~')),
    @(@(1, '&&& &&&&&'), @(15, '___\_/~\/~'))
)

# Cells of the bonsai: @{ r = row index (0 = top), c = art column, ch, col }.
function Get-BonsaiCells([int]$seed) {
    $cells = [Collections.Generic.List[object]]::new()
    for ($r = 0; $r -lt $bonsaiRows.Count; $r++) {
        # A row with a single segment is flattened by PowerShell: @(@(20,'&')) is @(20,'&').
        if ($bonsaiRows[$r][0] -is [array]) { $segs = $bonsaiRows[$r] } else { $segs = @(,$bonsaiRows[$r]) }
        foreach ($seg in $segs) {
            $text = $seg[1]
            for ($k = 0; $k -lt $text.Length; $k++) {
                $ch = $text[$k]
                if ($ch -eq ' ') { continue }
                $c = $seg[0] + $k
                if ($ch -eq '&') {
                    $hash = ($r * 7 + $c * 13 + ($seed % 11)) % 9
                    $leftGreen = ($c -lt 12) -or ($c -lt 22 -and $r -le 5)
                    $green = if ($hash -le 1) { -not $leftGreen } else { $leftGreen }
                    $col = if ($green) { if ($hash % 2 -eq 0) { '32' } else { '92' } } else { if ($hash % 2 -eq 0) { '38;5;167' } else { '38;5;209' } }
                } else { $col = '38;5;173' }
                $cells.Add(@{ r = $r; c = $c; ch = [string]$ch; col = $col })
            }
        }
    }
    return $cells
}
function MountainHeight([int]$c) {
    $v = [int][math]::Round(2.4 + 1.6 * [math]::Sin($c / 7.0) + 1.0 * [math]::Sin($c / 3.1 + 1))
    return [math]::Max(1, [math]::Min(3, $v))
}

# Stars: fixed positions (as fractions of the sky), each with its own twinkle speed and phase.
$starRnd = [Random]::new(11)
$stars = 1..30 | ForEach-Object {
    @{ fx = $starRnd.NextDouble(); fy = $starRnd.NextDouble(); ph = $starRnd.NextDouble() * 6.28; sp = 0.6 + $starRnd.NextDouble() * 1.6;
       big = ($starRnd.NextDouble() -lt 0.3) }
}
# Petals: each drifts down with its own speed and sway.
$petalRnd = [Random]::new(5)
$petals = 1..10 | ForEach-Object {
    @{ x0 = $petalRnd.NextDouble(); sp = 0.9 + $petalRnd.NextDouble() * 1.1; ph = $petalRnd.NextDouble() * 20; sway = 1.5 + $petalRnd.NextDouble() * 2 }
}

# Time zones (Windows ids): London handles BST/GMT automatically; Vietnam is UTC+7. Fall back to fixed offsets.
$tzLondon = try { [TimeZoneInfo]::FindSystemTimeZoneById('GMT Standard Time') } catch { [TimeZoneInfo]::Utc }
$tzVietnam = try { [TimeZoneInfo]::FindSystemTimeZoneById('SE Asia Standard Time') } catch { [TimeZoneInfo]::CreateCustomTimeZone('VN', [TimeSpan]::FromHours(7), 'VN', 'VN') }

Clear-Host
[Console]::CursorVisible = $false
$clock = [Diagnostics.Stopwatch]::StartNew()
$seed = Get-Random
$treeAt = 0.0
$baseKey = ''
$baseChars = $null; $baseCols = $null
$prevChars = $null; $prevCols = $null
$lastW = 0; $lastH = 0
try {
    while ($true) {
        $frameStart = $clock.ElapsedMilliseconds
        $W = [Console]::WindowWidth
        $H = [Console]::WindowHeight - 1
        $now = Get-Date
        $t = $clock.Elapsed.TotalSeconds
        # The big clock needs 8 rows; use it only when the whole 19-row bonsai still fits below it (plus tray and grass).
        $big = ($H -ge 34 -and $W -ge 40)
        $clockRows = if ($big) { 8 } else { 1 }
        $ground = $H - 1                 # grass row
        $potTop = $H - 5                 # four pot rows above the grass
        $th = $potTop - $clockRows       # rows available to the tree
        $mid = [int][math]::Floor($W / 2)
        if ($t - $treeAt -ge $TreeSeconds) { $seed = Get-Random; $treeAt = $t }

        if ($W -ne $lastW -or $H -ne $lastH) { Clear-Host; $prevChars = $null; $lastW = $W; $lastH = $H }

        # Spaces in the text are transparent, so layers can overlap (a pagoda in front of a mountain, ...).
        function Put([int]$r, [int]$c, [string]$text, [string]$col) {
            foreach ($ch in $text.ToCharArray()) {
                if ($ch -ne ' ' -and $r -ge 0 -and $r -lt $H -and $c -ge 0 -and $c -lt $W) { $chars[$r][$c] = [string]$ch; $cols[$r][$c] = $col }
                $c++
            }
        }
        function PutArt([string[]]$lines, [int]$r0, [int]$c0, [string]$col) {
            for ($i = 0; $i -lt $lines.Count; $i++) { Put ($r0 + $i) $c0 $lines[$i] $col }
        }
        # Like Put, but inner spaces are drawn too (they hide what is behind), e.g. the inside of the pot.
        function PutBody([int]$r, [int]$c, [string]$text, [string]$col) {
            $lead = $text.Length - $text.TrimStart().Length
            $t2 = $text.Trim()
            for ($k = 0; $k -lt $t2.Length; $k++) {
                $cc = $c + $lead + $k
                if ($r -ge 0 -and $r -lt $H -and $cc -ge 0 -and $cc -lt $W) { $chars[$r][$cc] = [string]$t2[$k]; $cols[$r][$cc] = $col }
            }
        }
        # Sky objects sit behind everything: they only draw on empty cells.
        function PutSky([int]$r, [int]$c, [string]$text, [string]$col) {
            foreach ($ch in $text.ToCharArray()) {
                if ($ch -ne ' ' -and $r -ge 0 -and $r -lt $H -and $c -ge 0 -and $c -lt $W -and $chars[$r][$c] -eq ' ') { $chars[$r][$c] = [string]$ch; $cols[$r][$c] = $col }
                $c++
            }
        }

        # ---- Static layers (rebuilt only on resize or a new bonsai) ----
        $key = "$W,$H,$seed"
        if ($key -ne $baseKey) {
            $baseKey = $key
            $chars = New-Object 'string[][]' $H
            $cols = New-Object 'string[][]' $H
            for ($r = 0; $r -lt $H; $r++) {
                $chars[$r] = [string[]]::new($W)
                $cols[$r] = [string[]]::new($W)
                for ($c = 0; $c -lt $W; $c++) { $chars[$r][$c] = ' ' }
            }
            # Mountains along the horizon
            for ($c = 0; $c -lt $W; $c++) {
                $mh = MountainHeight $c
                for ($k = 0; $k -lt $mh -and ($ground - 1 - $k) -gt $clockRows; $k++) {
                    $row = $ground - 1 - $k
                    if ($k -eq $mh - 1) {
                        $hl = MountainHeight ($c - 1); $hr = MountainHeight ($c + 1)
                        $ch = if ($hr -gt $mh) { '/' } elseif ($hr -lt $mh -and $hl -ge $mh) { '\' } elseif ($hl -lt $mh -and $hr -lt $mh) { '^' } else { '_' }
                        Put $row $c $ch '38;5;104'
                    } else {
                        Put $row $c '░' '38;5;60'
                    }
                }
            }
            if ($W -ge 34 -and $th -ge 8) { PutArt $moon $clockRows ($W - 9) '38;5;229' }
            if ($W -ge 64 -and $th -ge 9) { PutArt $pagoda ($ground - $pagoda.Count) ($mid + 17) '38;5;167' }
            if ($W -ge 50 -and $th -ge 7) { PutArt $lantern ($ground - $lantern.Count) ($mid - 22) '38;5;180' }
            # Bonsai (max 46 columns, centred) and pot
            # Bonsai: bottom row sits just above the tray, centred on it; rows that do not fit under the clock are cut.
            $artLeft = $mid - 23
            $artTop = $potTop - $bonsaiRows.Count
            foreach ($cell in (Get-BonsaiCells $seed)) {
                if (($artTop + $cell.r) -gt $clockRows) { Put ($artTop + $cell.r) ($artLeft + $cell.c) $cell.ch $cell.col }
            }
            # Wide bonsai tray: green rim with a tuft where the trunk grows, grey body, two feet.
            $pl = $mid - 15
            Put $potTop $pl ':___________./~~~\.___________:' '38;5;108'
            PutBody ($potTop + 1) $pl (' \' + (' ' * 27) + '/') '38;5;245'
            PutBody ($potTop + 2) $pl ('  \' + ('_' * 25) + '/') '38;5;245'
            Put ($potTop + 3) $pl ('   (_)' + (' ' * 19) + '(_)') '38;5;245'
            # Grass with flowers
            for ($c = 0; $c -lt $W; $c++) {
                if (($c * 13) % 17 -eq 0) { Put $ground $c '*' $(if (($c % 2) -eq 0) { '38;5;211' } else { '38;5;221' }) }
                else { Put $ground $c @('v', 'V', 'w', ',', '"')[($c * 7 + 3) % 5] '32' }
            }
            $baseChars = $chars; $baseCols = $cols
        }

        # ---- This frame: copy the static layers, add the moving ones ----
        $chars = New-Object 'string[][]' $H
        $cols = New-Object 'string[][]' $H
        for ($r = 0; $r -lt $H; $r++) { $chars[$r] = $baseChars[$r].Clone(); $cols[$r] = $baseCols[$r].Clone() }

        # Twinkling stars: brightness follows a sine wave, drawn as a grey ramp (232..255)
        $sky = $potTop - $clockRows - 5
        if ($sky -ge 2) {
            foreach ($s in $stars) {
                $b = (([math]::Sin($t * $s.sp + $s.ph) + 1) / 2)
                if ($b -lt 0.15) { continue }
                $gray = 238 + [int][math]::Round($b * 17)
                $ch = if ($s.big -and $b -gt 0.7) { '*' } else { '.' }
                PutSky ($clockRows + [int][math]::Floor($s.fy * $sky)) ([int][math]::Floor($s.fx * ($W - 1))) $ch "38;5;$gray"
            }
        }
        if ($th -ge 7) {
            # Clouds drift left to right at different speeds and wrap around
            $span = $W + 24
            PutSky ($clockRows + 1) ([int]((($t * 2.2) + 5) % $span) - 12) $cloudA[0] '38;5;245'
            PutSky ($clockRows + 2) ([int]((($t * 2.2) + 5) % $span) - 12) $cloudA[1] '38;5;245'
            PutSky ($clockRows + 4) ([int]((($t * 1.4) + $span * 0.6) % $span) - 12) $cloudB[0] '38;5;242'
            PutSky ($clockRows + 5) ([int]((($t * 1.4) + $span * 0.6) % $span) - 12) $cloudB[1] '38;5;242'
            # Birds fly right to left, flapping every ~0.3 s, with a gentle vertical bob
            for ($i = 0; $i -lt 3; $i++) {
                $bc = $W + 3 - [int]((($t * 4) + $i * ($W / 3.0)) % ($W + 6))
                $glyph = if ([int][math]::Floor($t / 0.3 + $i) % 2 -eq 0) { 'v' } else { '^' }
                $bob = [int][math]::Round([math]::Sin($t * 1.3 + $i * 2))
                PutSky ($clockRows + 2 + $i * 2 + $bob) $bc $glyph '97'
            }
        }
        # Lantern glow: warm flicker on the lit window
        if ($W -ge 50 -and $th -ge 7) {
            $warm = 214 + [int][math]::Round(([math]::Sin($t * 7) + [math]::Sin($t * 11.3)) + 2)
            Put ($ground - $lantern.Count + 2) ($mid - 22 + 3) '#' "38;5;$warm"
        }
        # Petals: smooth fall with sway; drawn in front of everything
        $area = [math]::Max(4, $ground - $clockRows)
        foreach ($p in $petals) {
            $fall = ($t * $p.sp + $p.ph) % $area
            $row = $clockRows + [int]$fall
            $col = [int](($p.x0 * $W + [math]::Sin($t * 0.8 + $p.ph) * $p.sway + $fall * 0.7) % $W)
            if ($col -lt 0) { $col += $W }
            $glyph = @('.', '*', '''', '~')[[int][math]::Floor($t * 2 + $p.ph) % 4]
            Put $row $col $glyph '38;5;218'
        }

        # Clock (on top)
        # Two clocks: London on the left, Vietnam on the right. Minutes, day, month and year are bold and bright.
        $zones = @(
            @{ tz = $tzLondon; label = 'LONDON (UK)'; short = 'UK'; accent = '1;38;5;117'; hour = '38;5;110' },
            @{ tz = $tzVietnam; label = 'VIỆT NAM'; short = 'VN'; accent = '1;38;5;209'; hour = '38;5;174' })
        $times = foreach ($z in $zones) { [TimeZoneInfo]::ConvertTime($now, $z.tz) }
        function PutDate([datetime]$d, [int]$row, [int]$cx) {
            $wd = $d.ToString('ddd', $inv) + ' '; $dd = $d.ToString('dd', $inv); $mo = $d.ToString(' MMM ', $inv); $yy = $d.ToString('yyyy', $inv)
            $c0 = [math]::Max(0, $cx - [int][math]::Floor(($wd.Length + $dd.Length + $mo.Length + $yy.Length) / 2))
            Put $row $c0 $wd '38;5;245'
            Put $row ($c0 + $wd.Length) $dd '1;97'
            Put $row ($c0 + $wd.Length + $dd.Length) $mo '1;38;5;215'
            Put $row ($c0 + $wd.Length + $dd.Length + $mo.Length) $yy '1;38;5;151'
        }
        if ($big) {
            for ($i = 0; $i -lt 2; $i++) {
                $z = $zones[$i]; $d = $times[$i]
                $cx = if ($i -eq 0) { [int][math]::Floor($W / 4) } else { [int][math]::Floor(3 * $W / 4) }
                $colon = if ($now.Second % 2 -eq 0) { ':' } else { ' ' }
                $text = $d.ToString('HH', $inv) + $colon + $d.ToString('mm', $inv)
                $total = 0
                foreach ($ch in $text.ToCharArray()) { $total += $font[[string]$ch][0].Length + 1 }
                Put 0 ($cx - [int][math]::Floor($z.label.Length / 2)) $z.label $z.accent
                for ($row = 0; $row -lt 5; $row++) {
                    $x = $cx - [int][math]::Floor(($total - 1) / 2)
                    $n = 0
                    foreach ($ch in $text.ToCharArray()) {
                        $g = $font[[string]$ch][$row]
                        $col = if ($n -ge 3) { '1;93' } elseif ($n -eq 2) { '90' } else { $z.hour }   # minutes bold yellow
                        Put (1 + $row) $x $g $col
                        $x += $g.Length + 1; $n++
                    }
                }
                PutDate $d 6 $cx
                $off = $z.tz.GetUtcOffset($now)
                $info = 'UTC' + $(if ($off.TotalMinutes -ge 0) { '+' } else { '-' }) + ([math]::Abs($off.Hours)).ToString('00') + ':' + ([math]::Abs($off.Minutes)).ToString('00') + '  ' + $now.ToString('ss', $inv) + 's'
                Put 7 ($cx - [int][math]::Floor($info.Length / 2)) $info '38;5;152'
            }
            for ($row = 0; $row -lt 8; $row++) { Put $row ([int][math]::Floor($W / 2)) '│' '38;5;238' }
        } else {
            # Compact: one line with both times, minutes bold.
            $line = ''
            $parts = @()
            for ($i = 0; $i -lt 2; $i++) {
                $parts += @{ s = $zones[$i].short + ' ' + $times[$i].ToString('HH:', $inv); c = $zones[$i].accent }
                $parts += @{ s = $times[$i].ToString('mm', $inv); c = '1;93' }
                $parts += @{ s = ' ' + $times[$i].ToString('dd MMM', $inv) + $(if ($i -eq 0) { ' | ' } else { '' }); c = '1;97' }
            }
            foreach ($p in $parts) { $line += $p.s }
            $x = [math]::Max(0, [int][math]::Floor(($W - $line.Length) / 2))
            foreach ($p in $parts) { Put 0 $x $p.s $p.c; $x += $p.s.Length }
        }

        # ---- Write only the cells that changed since the previous frame ----
        $sb = [Text.StringBuilder]::new()
        $curCol = $null
        for ($r = 0; $r -lt $H; $r++) {
            $rc = $chars[$r]; $rl = $cols[$r]
            $pc = if ($prevChars) { $prevChars[$r] } else { $null }
            $pl = if ($prevChars) { $prevCols[$r] } else { $null }
            $c = 0
            while ($c -lt $W) {
                if ($pc -and $pc[$c] -ceq $rc[$c] -and $pl[$c] -ceq $rl[$c]) { $c++; continue }
                [void]$sb.Append("$esc[$($r + 1);$($c + 1)H")
                while ($c -lt $W -and -not ($pc -and $pc[$c] -ceq $rc[$c] -and $pl[$c] -ceq $rl[$c])) {
                    $col = $rl[$c]
                    if ($col -ne $curCol) {
                        [void]$sb.Append($(if ($col) { "$esc[${col}m" } else { "$esc[0m" }))
                        $curCol = $col
                    }
                    [void]$sb.Append($rc[$c])
                    $c++
                }
            }
        }
        if ($sb.Length -gt 0) { [Console]::Write($sb.ToString() + "$esc[0m") }
        $prevChars = $chars; $prevCols = $cols

        $left = $FrameMs - ($clock.ElapsedMilliseconds - $frameStart)
        if ($left -gt 5) { Start-Sleep -Milliseconds $left } else { Start-Sleep -Milliseconds 5 }
    }
}
finally {
    [Console]::CursorVisible = $true
}
