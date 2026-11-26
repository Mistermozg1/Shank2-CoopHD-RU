# Applies the Shank 2 campaign co-op experiment to a game folder (default: the working copy).
# Every file it changes is backed up once as <file>.orig. Run with -Uninstall to restore.
param(
    [Parameter(Mandatory = $true)][string]$Game,
    [string]$ParamType = 'campaign',   # campaign | survival | sandbox
    [int]$SpawnOffset = 80,
    [single]$PanelShift = 0.62,
    [bool]$IntersectAll = $true,
    [string]$CamMaxZoom = '0.5', [string]$CamMinZoom = '0.24', [int]$CamEdgeX = 400, [int]$CamEdgeY = 320,
    [double]$GunDamage = 2.0,          # player firearm damage multiplier (hero stategraphs), 1 = vanilla
    [double]$PistolDamage = 2.0,       # extra multiplier for pistols on top of GunDamage (total x4)
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
$enc = [System.Text.Encoding]::GetEncoding(28591)   # byte-preserving
$src = Join-Path $PSScriptRoot 'files'

function Backup-Once($f) { if ((Test-Path $f) -and -not (Test-Path "$f.orig")) { Copy-Item $f "$f.orig" } }

if (-not (Test-Path (Join-Path $Game 'bin\shank2.exe'))) { throw "Not a Shank 2 folder: $Game" }

if ($Uninstall) {
    Get-ChildItem $Game -Recurse -Filter *.orig | ForEach-Object { Move-Item -Force $_.FullName ($_.FullName -replace '\.orig$','') ; "restored $($_.FullName)" }
    Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $Game 'data\gamemodeparams\coop.lua')
    return
}

# 1. game mode params file
$gm = Join-Path $Game 'data\gamemodeparams\coop.lua'
$t = [System.IO.File]::ReadAllText((Join-Path $src 'data\gamemodeparams\coop.lua'), $enc) -replace 'type = "\w+"', "type = `"$ParamType`""
[System.IO.File]::WriteAllText($gm, $t, $enc)

# 2. second spawn point next to the first one in each campaign level
Get-ChildItem (Join-Path $Game 'data-pc\levels') -Directory | Where-Object Name -like 'shank2_campaign*' | ForEach-Object {
    $f = Join-Path $_.FullName ($_.Name + '.lua')
    Backup-Once $f
    $t = [System.IO.File]::ReadAllText("$f.orig", $enc)
    $rx = [regex]'(\r?\n(\s*)\{\r?\n\s*Type = \[\[addspawnpoint\]\],\r?\n\s*position = \{(-?\d+), (-?\d+)\},\r?\n\s*\},)'
    $m = $rx.Match($t)
    if ($m.Success) {
        $i = $m.Groups[2].Value; $x = [int]$m.Groups[3].Value + $SpawnOffset; $y = $m.Groups[4].Value
        $extra = "`r`n$i{`r`n$i    Type = [[addspawnpoint]],`r`n$i    position = {$x, $y},`r`n$i},"
        $t = $t.Substring(0, $m.Index + $m.Length) + $extra + $t.Substring($m.Index + $m.Length)
        [System.IO.File]::WriteAllText($f, $t, $enc)
        "spawn2 added: $($_.Name) ($x,$y)"
    } else {
        # level has no spawn points (slums, tanker, resort): the shared spawn 00769FD0 bails out without them,
        # so add two placeholder points; the exe moves P2 next to P1 right after spawning (cave B).
        $m2 = [regex]::Match($t, 'Actions =\r?\n\{\r?\n')
        if (-not $m2.Success) { throw "Actions list not found in $f" }
        $extra = "    {`r`n        Type = [[addspawnpoint]],`r`n        position = {0, 0},`r`n    },`r`n    {`r`n        Type = [[addspawnpoint]],`r`n        position = {$SpawnOffset, 0},`r`n    },`r`n"
        $t = $t.Substring(0, $m2.Index + $m2.Length) + $extra + $t.Substring($m2.Index + $m2.Length)
        [System.IO.File]::WriteAllText($f, $t, $enc)
        "placeholder spawn points added: $($_.Name)"
    }
}

# 2a. region triggers (scripted cameras, fights, transitions) fire only when ALL players are inside:
#     the engine's own IntersectAll flag. In single player "all" = the one hero.
Get-ChildItem (Join-Path $Game 'data-pc\levels') -Directory | Where-Object Name -like 'shank2_campaign*' | ForEach-Object {
    $f = Join-Path $_.FullName ($_.Name + '.lua')
    $t = [System.IO.File]::ReadAllText($f, $enc)
    $n = ([regex]::Matches($t, 'IntersectAll = false')).Count
    if ($IntersectAll) { $t = $t -replace 'IntersectAll = false', 'IntersectAll = true' }
    [System.IO.File]::WriteAllText($f, $t, $enc)
    if ($IntersectAll) { "IntersectAll -> true: $($_.Name) ($n triggers)" }
}

# 2b. second player panel in the campaign HUD: copy root node "playerui" as "playeru2", shifted right
Add-Type -Path (Join-Path $PSScriptRoot 'tools\Chui.cs')
$chui = Join-Path $Game 'data-pc\ui\campaignscreen.chui'
Backup-Once $chui
$cb = [IO.File]::ReadAllBytes("$chui.orig")
$tc = 0; $nodes = [Chui]::Parse($cb, [ref]$tc)
$pu = $nodes | Where-Object { $_.Name -eq 'playerui' -and $_.Start -ge [Chui]::RootCountOff } | Select-Object -First 1
if (-not $pu) { throw 'playerui root node not found in campaignscreen.chui' }
$copy = [byte[]]$cb[$pu.Start..($pu.End - 1)]
$nameRel = $pu.NameOff - $pu.Start + 1                        # skip the length byte
[byte[]][char[]]'playeru2' | ForEach-Object -Begin { $i = 0 } -Process { $copy[$nameRel + $i] = $_; $i++ }
$xRel = $pu.PosOff - $pu.Start
$x = [BitConverter]::ToSingle($copy, $xRel) + $PanelShift
[BitConverter]::GetBytes([single]$x).CopyTo($copy, $xRel)
$out = New-Object byte[] ($cb.Length + $copy.Length)
[Array]::Copy($cb, $out, $cb.Length)
[Array]::Copy($copy, 0, $out, $cb.Length, $copy.Length)
$rc = [BitConverter]::ToInt32($out, [Chui]::RootCountOff) + 1
[BitConverter]::GetBytes([int]$rc).CopyTo($out, [Chui]::RootCountOff)
[void][Chui]::Parse($out, [ref]$tc)                          # must still parse
[IO.File]::WriteAllBytes($chui, $out)
"campaignscreen.chui: added root 'playeru2' at x=$x ($rc roots)"

# 2c. hero stategraphs: no P1/P2 labels and no player outline glow in co-op (they come from the
#     "multiplayer" branch of spawnPlayerIndicators; the flag itself must stay on for revive).
#     Bytecode is decompiled to a plain Lua table (tools\LuaUndump.cs) and written back as text.
if (-not ('LuaUndump' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'tools\LuaUndump.cs') }
foreach ($hero in 'shank', 'corina') {
    $sg = Join-Path $Game "data\stategraphs\$hero.lua"
    Backup-Once $sg
    $lua = [LuaUndump]::Table([LuaUndump]::Load("$sg.orig"))
    $blk = '\{(?:[^{}]|\{[^{}]*\})*\}'
    $n1 = 0; $n2 = 0
    $lua = [regex]::Replace($lua, $blk, [System.Text.RegularExpressions.MatchEvaluator]{
        param($m) $v = $m.Value
        if ($v -match 'Type = "SpawnFX"' -and $v -match 'fx = "player_[12]"') { $script:n1++; return '{ Type = "killfollowFX", name = "coop_none", particles = false, }' }
        if ($v -match 'Type = "pegeffectaction"' -and $v -match 'filename = "(red|blue)_glow\.peg"' -and $v -match 'stop = false') { $script:n2++; return ($v -replace 'stop = false', 'stop = true') }
        return $v })
    # firearm damage x $GunDamage: inside every "damage = { ... }" block whose own tags are an attack with a gun
    # (pistol, shotgun, minigun, uzi, revolver, turret, 50cal), multiply its own "damage = N". Throwing knives,
    # flamethrower and grenade launcher stay as they are. Enemies use their own stategraphs (unchanged).
    $n3 = 0; $n4 = 0
    if ($GunDamage -ne 1 -or $PistolDamage -ne 1) {
        $lines = $lua -split "`n"; $guns = 'pistol|shotgun|minigun|uzi|revolver|turret|50cal'
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -notmatch '^\s*damage = \{\s*$') { continue }
            $depth = 0; $numLine = -1; $tags = $null
            for ($j = $i; $j -lt $lines.Count; $j++) {
                $l = $lines[$j]
                if ($j -gt $i -and $depth -eq 1) {
                    if ($l -match '^\s*damage = (-?[\d.]+),') { $numLine = $j }
                    elseif ($l -match '^\s*tags = "([^"]*)"') { $tags = $matches[1] }
                }
                $depth += ([regex]::Matches($l, '\{')).Count - ([regex]::Matches($l, '\}')).Count
                if ($depth -le 0) { break }
            }
            if ($numLine -ge 0 -and $tags -and $tags -match '\battack\b' -and $tags -match "\b($guns)\b" -and $tags -notmatch '\bthrowingknife\b') {
                # pistols (Shank "pistol", Corina "revolver") get an extra x $PistolDamage on top
                $k = $GunDamage; if ($tags -match '\b(pistol|revolver)\b') { $k *= $PistolDamage; $n4++ }
                $lines[$numLine] = [regex]::Replace($lines[$numLine], '(damage = )(-?[\d.]+)', { param($m) $m.Groups[1].Value + ([double]$m.Groups[2].Value * $k).ToString([Globalization.CultureInfo]::InvariantCulture) })
                $n3++
            }
        }
        $lua = $lines -join "`n"
    }
    [IO.File]::WriteAllText($sg, $lua, (New-Object System.Text.UTF8Encoding $false))
    "stategraph $hero : removed $n1 P1/P2 labels, $n2 glow effects, gun damage x$GunDamage in $n3 attacks (pistol x$($GunDamage*$PistolDamage) in $n4) (written as text Lua)"
}

# 2c2. "Evil" Shank skin (ЗЛЮКА): password = true hides it until a store entitlement / code is confirmed (Origin era),
#      which can't happen here. It is already default = true, so password = false makes it available from the start.
$sk = Join-Path $Game 'data\bootstrap\skins.lua'
Backup-Once $sk
$st = [IO.File]::ReadAllText("$sk.orig", $enc)
$st2 = [regex]::Replace($st, '(?s)(name = "evil",.*?)password = true,', '$1password = false,')
if ($st2 -eq $st) { throw 'evil skin password flag not found in skins.lua' }
[IO.File]::WriteAllText($sk, $st2, $enc)
"skins.lua: Evil Shank skin unlocked (password = false)"

# 2d. default campaign camera (id 1): SurvivalCameraDefinition keeps every player in frame (zooms out when
#     they separate). Max zoom = the campaign's 0.5 so single player looks like before.
$cam = Join-Path $Game 'data\defaultcamera.lua'
Backup-Once $cam
$ct = [IO.File]::ReadAllText("$cam.orig", $enc)
$newCam = @"
	-- Default Campaign camera (co-op mod: keeps both heroes in frame)
    {
        Parameters =
        {
            id = 1,
			ease_duration = 0.8,
			ease_blend = 9,
		},
		EdgeBuffer = { $CamEdgeX, $CamEdgeY },
		CenterOffset = { 0, 0 },
		MaxZoomValue = $CamMaxZoom,
		MinZoomValue = $CamMinZoom,
		ZoomInP = .00125,
		ZoomOutP = .025,
		PanP = .02,
        Type = "SurvivalCameraDefinition",
    },
"@
$ct2 = [regex]::Replace($ct, '(?s)\t-- Default Campaign camera\r?\n\s*\{\s*Parameters\s*=\s*\{\s*id = 1,.*?Type = "FollowCameraDefinition",\r?\n\s*\},\r?\n', ($newCam -replace "`r?`n", "`r`n") + "`r`n")
if ($ct2 -eq $ct) { throw 'campaign camera block not found in defaultcamera.lua' }
[IO.File]::WriteAllText($cam, $ct2, $enc)
"defaultcamera.lua: campaign camera -> SurvivalCameraDefinition (zoom $CamMinZoom..$CamMaxZoom)"

# 3. list the campaign levels in the survival/multiplayer level select
$lv = Join-Path $Game 'data\levels.lua'
Backup-Once $lv
$levels = [System.IO.File]::ReadAllText("$lv.orig", $enc)
$camp = [System.IO.File]::ReadAllText((Join-Path $Game 'data\campaigns.lua'), $enc)
$entries = foreach ($m in [regex]::Matches($camp, '(?s)\{\s*id = (\d+),\s*filename = "([^"]+)",\s*name = "([^"]*)",\s*description = "([^"]*)",\s*fullscreenimage = "([^"]+)",\s*thumbnailimage = "([^"]+)",\s*lockedthumbnailimage = "([^"]+)"')) {
    $g = $m.Groups
@"
	{
		id = $(100 + [int]$g[1].Value),
		filename= [[$($g[2].Value)]],
		name=[[$($g[3].Value)]],
		description=[[$($g[4].Value)]],
		fullscreenimage = "$($g[5].Value)",
		thumbnailimage = "$($g[6].Value)",
		lockedthumbnailimage = "$($g[7].Value)",
		paramfile="coop",
		Tags= {"survival"},
	},
"@
}
$levels = $levels -replace '(?s)\}\s*$', (($entries -join "`r`n") + "`r`n}`r`n")
[System.IO.File]::WriteAllText($lv, $levels, $enc)
"levels.lua: added $(@($entries).Count) campaign levels (paramfile=coop, type=$ParamType)"

# 4. Russian UI text overlaps (level intro subtitle, selected level name)
& (Join-Path $PSScriptRoot 'fix-ui-text.ps1') -Game $Game
