# Russian text in the fan translation is larger than the English layout expects:
#  - level intro title (campaignscreen.chui, group 'title'): subtitle line2 overlaps the big red line1.
#    line2 is moved down; line1/line2 are widened so long texts never count as wrapped (a "wrapped"
#    label is centred differently, which made the gap differ between levels).
#  - level select (levelselectscreen.chui): long level names (wider than the 0.25 label) were laid out as
#    wrapped and drawn half a line higher, under the thumbnail; labelLevelName is widened (y kept).
# Sets absolute values (idempotent). Backups: <file>.orig (once).
param([Parameter(Mandatory = $true)][string]$Game,
      # layout values default to the ORIGINAL ones (the font fix in step 3 is enough); kept as knobs
      [single]$Line2Y = -0.06527, [single]$Line1W = 0.55920, [single]$Line2W = 0.58180, [single]$LevelNameY = -0.09961, [single]$LevelNameW = 0.25, [single]$TipScale = 0.9, [single]$ApplyW = 0.20)
$ErrorActionPreference = 'Stop'
if (-not ('Chui' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'tools\Chui.cs') }
function Backup-Once($f) { if ((Test-Path $f) -and -not (Test-Path "$f.orig")) { Copy-Item $f "$f.orig" } }
function Set-F($b, $off, [single]$v) { [BitConverter]::GetBytes($v).CopyTo($b, $off) }
function Get-Node($nodes, $name, $parentName) {
    $p = $null; foreach ($n in $nodes) { $s = Find-In $n $name $parentName $null; if ($s) { return $s } }; throw "node '$name' (in '$parentName') not found"
}
function Find-In($n, $name, $parentName, $par) {
    if ($n.Name -eq $name -and ($parentName -eq $null -or ($par -and $par.Name -eq $parentName))) { return $n }
    foreach ($k in $n.Kids) { $r = Find-In $k $name $parentName $n; if ($r) { return $r } }; return $null
}

# 1. level intro title
$f = Join-Path $Game 'data-pc\ui\campaignscreen.chui'; Backup-Once $f
$b = [IO.File]::ReadAllBytes($f); $tc = 0; $nodes = [Chui]::Parse($b, [ref]$tc)
$l1 = Get-Node $nodes 'line1' 'title'; $l2 = Get-Node $nodes 'line2' 'title'
Set-F $b ($l1.PosOff + 8) $Line1W
Set-F $b ($l2.PosOff + 4) $Line2Y; Set-F $b ($l2.PosOff + 8) $Line2W
# tutorial tip box (group 'tip': bg image 'New Widget' + label 'tipTXT'): scaled by $TipScale around its
# top-right corner (original values hard-coded so the step stays idempotent)
$tip = Get-Node $nodes 'tip' $null; $bg = $tip.Kids | Where-Object Name -eq 'New Widget'; $tt = $tip.Kids | Where-Object Name -eq 'tipTXT'
$o = @{ bg = @(0.76953, 0.59792, 0.30625, 0.16806); tt = @(0.76985, 0.59735, 0.28750, 0.13333) }
$cr = $o.bg[0] + $o.bg[2] / 2; $ct = $o.bg[1] + $o.bg[3] / 2      # right / top edge (y grows upward)
foreach ($p in @(@($bg, $o.bg), @($tt, $o.tt))) {
    $n = $p[0]; $v = $p[1]
    Set-F $b ($n.PosOff)      ($cr + ($v[0] - $cr) * $TipScale)
    Set-F $b ($n.PosOff + 4)  ($ct + ($v[1] - $ct) * $TipScale)
    Set-F $b ($n.PosOff + 8)  ($v[2] * $TipScale)
    Set-F $b ($n.PosOff + 12) ($v[3] * $TipScale)
}
Set-F $b ($tt.End - 4) (35 * $TipScale)                            # label font size (last field)
[void][Chui]::Parse($b, [ref]$tc); [IO.File]::WriteAllBytes($f, $b)
"campaignscreen.chui: title line2 y=$Line2Y, w line1=$Line1W line2=$Line2W; tip box x$TipScale"

# 2. level select: selected level name
$f = Join-Path $Game 'data-pc\ui\levelselectscreen.chui'; Backup-Once $f
$b = [IO.File]::ReadAllBytes($f)                      # Chui.cs can't parse list nodes (0x11): locate by name
$s = [Text.Encoding]::GetEncoding(28591).GetString($b); $nm = [char]14 + 'labelLevelName'
$i = $s.IndexOf($nm); if ($i -lt 4 -or $s.IndexOf($nm, $i + 1) -ge 0 -or [BitConverter]::ToInt32($b, $i - 4) -ne 4) { throw 'labelLevelName not found exactly once' }
Set-F $b ($i + $nm.Length + 4) $LevelNameY; Set-F $b ($i + $nm.Length + 8) $LevelNameW
[IO.File]::WriteAllBytes($f, $b)
"levelselectscreen.chui: labelLevelName y=$LevelNameY w=$LevelNameW"

# 2b. (removed) button overlay template tweaks were not the cause of the cut "ВЫБРАТ": the difficulty screen drops the
#     last character of its prompt string; fixed in patch-exe.ps1 (trailing space). Template stays original.
$f = Join-Path $Game 'data-pc\ui\buttonoverlayscreen.chui'; if (Test-Path "$f.orig") { Copy-Item "$f.orig" $f -Force; Remove-Item "$f.orig"; 'buttonoverlayscreen.chui: restored original' }

# 2c. text fixes in .chui files. Strings are length-prefixed (u8) and nothing in a .chui refers to offsets, so the
#     length may change. Built from <file>.orig every run. The engine silently DROPS glyphs that don't fit a label box
#     (highlighted buttons draw bigger): a trailing space makes the dropped glyph the space.
#     Fan font encoding: r=Я i=И v=Ш p=Ь h=П x=Э g=Ж z=З k=Ы ...
$enc = [Text.Encoding]::GetEncoding(28591)
$chuiText = [ordered]@{
    'helpoptionsdialog.chui' = @(,@('ydAliTp COXPAHEH.', 'ydAliTp COXPAHEHir'))         # УДАЛИТЬ СОХРАНЕН. -> СОХРАНЕНИЯ
    'settingsdialog.chui'    = @(@('COOTHOvEHiE CTOPOH', 'COOTH. CTOPOH'),                # СООТНОШЕНИЕ СТО(РОН) didn't fit
                                 @('|BUT1 OTMEHiTp izMEHEHir', '|BUT1 OTMEHiTp'))         # ОТМЕНИТЬ ИЗМЕНЕН(ИЯ) when highlighted
}
foreach ($fn in $chuiText.Keys) {
    $f = Join-Path $Game "data-pc\ui\$fn"; Backup-Once $f
    $b = [IO.File]::ReadAllBytes("$f.orig")
    foreach ($pr in $chuiText[$fn]) {
        $old = $pr[0]; $new = $pr[1]; $s = $enc.GetString($b); $i = $s.IndexOf([char]$old.Length + $old)
        if ($i -lt 0 -or $s.IndexOf([char]$old.Length + $old, $i + 1) -ge 0) { throw "'$old' not found exactly once in $fn" }
        $nb = New-Object byte[] ($b.Length + $new.Length - $old.Length)
        [Array]::Copy($b, 0, $nb, 0, $i); $nb[$i] = [byte]$new.Length; $enc.GetBytes($new).CopyTo($nb, $i + 1)
        [Array]::Copy($b, $i + 1 + $old.Length, $nb, $i + 1 + $new.Length, $b.Length - $i - 1 - $old.Length)
        $b = $nb; "${fn}: '$old' -> '$new'"
    }
    if ($fn -eq 'settingsdialog.chui') {
        # "ПРИМЕНИТЬ" lost Ь when highlighted (bigger): buttonApply box w 0.1563 -> $ApplyW. Icon + text are centred in
        # the box, so the centre x stays (moving it shifted the whole button onto "ОТМЕНИТЬ").
        $s = $enc.GetString($b); $i = $s.IndexOf([char]11 + 'buttonApply' + [char]0); if ($i -lt 0) { throw 'buttonApply node not found' }
        $o = $i + 12; $w0 = [BitConverter]::ToSingle($b, $o + 8)
        Set-F $b ($o + 8) $ApplyW
        "${fn}: buttonApply w $([Math]::Round($w0,4)) -> $ApplyW"
    }
    [IO.File]::WriteAllBytes($f, $b)
}

# 2d. Evil Shank skin (unlocked by install.ps1): the campaign screens have no "evil" state in their skin images
#     (survival screens do) -> no face at the health bar / in the loadout circle. Add the same entries the survival
#     screens use. Skipped where an "evil" state already exists (idempotent).
if (-not ('ChuiImg' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'tools\ChuiImg.cs') }
$evilAdds = @(
    @('campaignscreen.chui',         'face',     'shank',  'skin/skin_Evil.tex'),        # HUD face at the health bar
    @('singleplayerloadoutscreen.chui', 'img',   'yakuza', 'skin/skin_Evil.tex'),        # loadout: round face
    @('singleplayerloadoutscreen.chui', 'portrait', 'shank', 'skin/portraits_Evil.tex'), # loadout: big portrait
    @('survivalpostgamescreen.chui', 'Face',     'yakuza', 'skin/skin_Evil.tex'))
foreach ($a in $evilAdds) {
    $f = Join-Path $Game "data-pc\ui\$($a[0])"; Backup-Once $f
    $b = [IO.File]::ReadAllBytes($f)
    $imgs = @([ChuiImg]::Find($b) | Where-Object { $_.Name -eq $a[1] -and ($_.States | ForEach-Object { $_[0] }) -contains $a[2] })
    if ($imgs.Count -eq 0) { throw "image '$($a[1])' with state '$($a[2])' not found in $($a[0])" }
    $n = 0
    foreach ($im0 in $imgs) {
        $im = [ChuiImg]::Find($b) | Where-Object { $_.Name -eq $a[1] -and $_.Start -ge $im0.Start } | Select-Object -First 1   # offsets move after an insert
        if (($im.States | ForEach-Object { $_[0] }) -contains 'evil') { continue }
        $b = [ChuiImg]::AddState($b, $im, 'evil', $a[3], [uint32]4294967295); $n++
    }
    [IO.File]::WriteAllBytes($f, $b)
    "$($a[0]): '$($a[1])' + evil state ($n added)"
}

# 3. the real cause: in the fan fonts 'j' holds the Cyrillic Й, its breve starts above the cap line (yoffset < 0).
#    The engine lifts a single-line label when the text's glyph extent (lowest bottom - highest top) reaches the
#    font lineHeight: bronic24 "домоЙ" -2..22 = 24 >= 24, bronic50 "милицеЙская" (Й + Ц) -1..50 >= 49.
#    Glyphs stay untouched (the breve has no empty rows to crop); lineHeight is raised to the largest letter
#    extent + 1 so no text reaches it. Side effect: multi-line text in these fonts is spaced a bit wider.
foreach ($fn in 'bronic24', 'bronic50', 'flying24', 'flying50', 'flying100', 'antilles24') {   # flying50: level intro title
    $f = Join-Path $Game "data-pc\bootstrap\fonts\$fn.fnt"; Backup-Once $f
    $x = [IO.File]::ReadAllText("$f.orig")
    $lh = [int][regex]::Match($x, 'lineHeight="(\d+)"').Groups[1].Value
    $top = 999; $bot = -999
    foreach ($m in [regex]::Matches($x, '<char id="(\d+)"[^>]*?height="(\d+)"[^>]*?yoffset="(-?\d+)"')) {
        $id = [int]$m.Groups[1].Value
        if ($id -lt 33 -or $id -gt 126 -or $id -in 40, 41, 44, 59, 91, 93, 95, 123, 124, 125) { continue }   # letters/digits only
        $t = [int]$m.Groups[3].Value; $b = $t + [int]$m.Groups[2].Value
        if ($t -lt $top) { $top = $t }; if ($b -gt $bot) { $bot = $b }
    }
    $new = [Math]::Max($lh, $bot - $top + 1)
    [IO.File]::WriteAllText($f, ($x -replace 'lineHeight="\d+"', "lineHeight=`"$new`""))
    "$fn.fnt: lineHeight $lh -> $new (letter extent $top..$bot)"
}
foreach ($fn in 'bronic50_lh') {                       # restore if an earlier version of this script cropped Й
    $f = Join-Path $Game "data-pc\bootstrap\fonts\$fn.fnt"; if (Test-Path "$f.orig") { Copy-Item "$f.orig" $f -Force; Remove-Item "$f.orig"; "$fn.fnt: restored" }
}
