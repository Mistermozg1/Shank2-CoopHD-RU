# Builds bin\Shank2_coop.exe from Shank2_RUS.exe (source exe is not modified). Patch #2:
#  - campaign setup (0074CFA0) also fills the player-2 slot (same hero/skin/weapons, controller = p1==0 ? 1 : 0)
#  - end of cCampaignGameMode::Init (0076B380) calls a copy of the shared spawn function 00769FD0
#    with the player-1 block skipped, so player 2 is spawned like in Survival.
# New code lives in an added PE section ".coop". Needs tools-dl\iced-1.21.0\Iced.dll.
param([Parameter(Mandatory = $true)][string]$Game, [string]$Source = 'Shank2_RUS.exe', [string]$Out = 'Shank2_coop.exe',
      [single]$LeashDist = 1e9, [single]$LeashTime = 1.2, [single]$LeashBehind = 1700, [single]$RunTime = 3.0, [single]$RunStop = 800, [single]$MaxSep = 1600,
      [single]$ZoomFrac = 0.9, [single]$ZoomFracY = 0.8, [single]$ZoomMin = 0.5625, [single]$LookAhead = 0, [single]$EdgeJoin = 0.25, [int]$TileSize = 512, [bool]$LargeAddress = $true)   # 512: all tiles.zip are built x2 (build-upscale.ps1); 256 = vanilla tiles
# TileSize: size of the level-tile texture pool (256 = vanilla). Upscaled backgrounds need 512 (x2) or 1024 (x4), and then
# EVERY tiles.zip must hold tiles of that size. LargeAddress: set the 4 GB flag on the exe.
# EdgeJoin: static (positional) cameras: a hero can't walk out of the frame (ZoomFrac of the screen) unless the partner
# is within EdgeJoin of the screen width of that edge (then both can leave together, e.g. into a region trigger).
# LookAhead: rail cameras lead in P1's facing direction; in co-op (both alive) that lead is scaled by this (0 = centred, 1 = vanilla).
# Rail cameras (most campaign scenes): zoom out while the gap between heroes exceeds ZoomFrac of the screen width
# (ZoomFracY of the height), down to ZoomMin * the scene's zoom (0.5 = up to 2x further out); there the wall stops them
# (wall = ZoomFrac of the fully zoomed-out screen). Same idea as Shank 1's MultiplayerRailCamera + 1800-unit tether.
# MaxSep: invisible wall, heroes can't get further apart horizontally than this (level units).
# Catch-up teleport: heroes apart > LeashDist for LeashTime s -> rear hero reappears LeashBehind behind the leader and
# auto-runs until RunStop. Disabled by default (LeashDist 1e9): the owner prefers region triggers that need both players
# (install.ps1 -IntersectAll). Use -LeashDist 1400 to re-enable.
$ErrorActionPreference = 'Stop'
$iced = Join-Path $PSScriptRoot 'Iced.dll'   # Iced 1.21.0 (MIT, nuget.org/packages/Iced), netstandard2.0 build
[void][Reflection.Assembly]::LoadFrom($iced)
if (-not ('CoopPatch' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'tools\CoopPatch.cs') -ReferencedAssemblies $iced,'System.Runtime','netstandard' }
[CoopPatch]::LeashDist = $LeashDist; [CoopPatch]::LeashTime = $LeashTime; [CoopPatch]::LeashBehind = $LeashBehind; [CoopPatch]::RunTime = $RunTime; [CoopPatch]::RunStop = $RunStop; [CoopPatch]::MaxSep = $MaxSep
[CoopPatch]::ZoomFrac = $ZoomFrac; [CoopPatch]::ZoomFracY = $ZoomFracY; [CoopPatch]::ZoomMin = $ZoomMin; [CoopPatch]::LookAhead = $LookAhead; [CoopPatch]::EdgeJoin = $EdgeJoin; [CoopPatch]::TileSize = $TileSize; [CoopPatch]::LargeAddress = $LargeAddress
[CoopPatch]::Build((Join-Path $Game "bin\$Source"), (Join-Path $Game "bin\$Out"), 0x0083AC48)   # 0x0083AC48 = "player2"

# Difficulty screen button prompt "|FORWARD ВЫБРАТЬ" (string at 0090201E, used by 0077A2D0 / 007800A6) shows its last
# letter cut ("ВЫБРАТ", also in the original). Test: append a space (the bytes after it are unused zero padding), so the
# dropped last character is the space. File offset 0x4F301E (.rdata: VA - 0x40F000; sections before .coop are unchanged).
$exe = Join-Path $Game "bin\$Out"; $eb = [IO.File]::ReadAllBytes($exe); $so = 0x4F301E
$want = [Text.Encoding]::GetEncoding(28591).GetBytes("|FORWARD BkbPATp")
$ok = $true; for ($k = 0; $k -lt $want.Length; $k++) { if ($eb[$so + $k] -ne $want[$k]) { $ok = $false } }
if ($ok -and $eb[$so + 16] -eq 0 -and $eb[$so + 17] -eq 0) { $eb[$so + 16] = 0x20; [IO.File]::WriteAllBytes($exe, $eb); "difficulty prompt: trailing space added" }
elseif ($ok -and $eb[$so + 16] -eq 0x20) { "difficulty prompt: already patched" } else { Write-Warning "difficulty prompt string not found, not patched" }

# Untranslated English in the video-mode confirm dialog (the fan font draws lowercase latin as cyrillic -> gibberish).
# Written in the fan font's encoding (x = Э, g = Ж, i = И, z = З, p = Ь; cf. "xKChOPT" = ЭКСПОРТ). In-place, never longer
# than the original string (rest zero-filled).
$enc = [Text.Encoding]::GetEncoding(28591); $eb = [IO.File]::ReadAllBytes($exe); $chg = $false
foreach ($t in @(@(0x43C2E8, 'Accept Changes?', 'COXPAHiTp?'), @(0x43C2F8, 'Graphics Mode Changed', 'PEgiM xKPAHA izMEHEH'))) {
    $off = $t[0]; $orig = $enc.GetBytes($t[1]); $new = $enc.GetBytes($t[2])
    $cur = $enc.GetString($eb, $off, $orig.Length)
    if ($cur -eq $t[1] -and $eb[$off + $orig.Length] -eq 0) {
        for ($k = 0; $k -lt $orig.Length; $k++) { $eb[$off + $k] = if ($k -lt $new.Length) { $new[$k] } else { 0 } }; $chg = $true; "translated: $($t[1])"
    } elseif ($cur.StartsWith($t[2])) { "already translated: $($t[1])" } else { Write-Warning "string '$($t[1])' not found at 0x$('{0:X}' -f $off)" }
}
# Resolution spinner "%dx%d (%d:%d)": the fan font draws 'x' as Э ("2560Э1440"); 'X' is drawn as Х, which looks right.
$ro = 0x43C310
if ($enc.GetString($eb, $ro, 13) -eq '%dx%d (%d:%d)') { $eb[$ro + 2] = [byte][char]'X'; $chg = $true; 'resolution format: x -> X' }
elseif ($enc.GetString($eb, $ro, 13) -eq '%dX%d (%d:%d)') { 'resolution format: already patched' } else { Write-Warning 'resolution format string not found' }
if ($chg) { [IO.File]::WriteAllBytes($exe, $eb) }
