# Shank 2: Co-op + HD + RU — установщик.
# Кооп кампании на двоих, HD-текстуры (x2), исправления русского текста, русская озвучка.
# Оригинальные файлы игры сохраняются рядом как <файл>.orig; удаление (-Uninstall) возвращает их.
#
#   setup.ps1 [-Game <папка игры>] [-NoHD] [-NoVoice] [-Uninstall]
#
# Пакеты HD и озвучки (архивы из Releases) кладутся в папку packs рядом с этим файлом, распаковывать их не нужно.
param(
    [string]$Game,
    [switch]$NoHD,
    [switch]$NoVoice,
    [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
$Here = $PSScriptRoot
$ShankSha = '5810EAAE793A2387F504D748B3DC14136882B34273AF3B39B071D7EF02EE0E85'   # bin\shank2.exe, на который рассчитан патч
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
if (-not ('BinPatch' -as [type])) { Add-Type -Path (Join-Path $Here 'tools\BinPatch.cs') }

function Say($t, $c = 'Gray') { Write-Host $t -ForegroundColor $c }
function Test-Game($p) { $p -and (Test-Path (Join-Path $p 'bin\shank2.exe')) -and (Test-Path (Join-Path $p 'data-pc')) }

# --- папка игры
if (-not $Game) {
    foreach ($c in @((Split-Path $Here -Parent), (Get-Location).Path)) { if (Test-Game $c) { $Game = $c; break } }
}
if (-not $Game) {
    Add-Type -AssemblyName System.Windows.Forms
    $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
    $dlg.Description = 'Выберите папку Shank 2 (в ней есть bin, data и data-pc)'
    if ($dlg.ShowDialog() -eq 'OK') { $Game = $dlg.SelectedPath }
}
if (-not (Test-Game $Game)) { throw "Это не папка Shank 2 (нет bin\shank2.exe и data-pc): '$Game'" }
$Game = (Resolve-Path $Game).Path
Say "Папка игры: $Game" 'Cyan'

$coopExe = Join-Path $Game 'bin\Shank2_coop.exe'
$marker = Join-Path $Game 'coopmod-installed.txt'

if ($Uninstall) {
    & (Join-Path $Here 'scripts\install.ps1') -Game $Game -Uninstall | ForEach-Object { Say $_ }
    Remove-Item -Force -ErrorAction SilentlyContinue $coopExe, $marker
    Say 'Мод удалён, оригинальные файлы возвращены.' 'Green'
    return
}

# --- проверки
$sha = (Get-FileHash (Join-Path $Game 'bin\shank2.exe') -Algorithm SHA256).Hash
if ($sha -ne $ShankSha) {
    throw "bin\shank2.exe другой версии (SHA256 $sha). Мод рассчитан на PC-версию 1.0 (exe от 2012-03-05, SHA256 $ShankSha)."
}
$camp = [IO.File]::ReadAllText((Join-Path $Game 'data\campaigns.lua'), [Text.Encoding]::GetEncoding(28591))
if ($camp -notmatch 'TEMHAr') {
    throw 'В игре нет русского текста (data\campaigns.lua на английском). Сначала установите русификатор текста, см. README.'
}

# --- пакеты
function Find-Pack($pattern) {
    $dirs = @((Join-Path $Here 'packs'), $Here) | Where-Object { Test-Path $_ }
    foreach ($d in $dirs) { $f = Get-ChildItem $d -Filter $pattern -File | Sort-Object Name | Select-Object -Last 1; if ($f) { return $f.FullName } }
    $null
}
function Install-Pack($zip, $name) {
    Say "Установка пакета $name ($([IO.Path]::GetFileName($zip)))..." 'Cyan'
    $z = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $n = 0
        foreach ($e in $z.Entries) {
            if (-not $e.Name) { continue }
            $rel = $e.FullName -replace '/', '\'
            if ($rel -match '(^|\\)\.\.(\\|$)' -or [IO.Path]::IsPathRooted($rel)) { throw "Плохой путь в архиве: $rel" }
            $dst = Join-Path $Game $rel
            New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
            if ((Test-Path $dst) -and -not (Test-Path "$dst.orig")) { Copy-Item $dst "$dst.orig" }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dst, $true)
            $n++; if ($n % 200 -eq 0) { Say "  $n / $($z.Entries.Count)" }
        }
        Say "  $name`: $n файлов" 'Green'
    } finally { $z.Dispose() }
}

$hdZip = if ($NoHD) { $null } else { Find-Pack 'Shank2-HD*.zip' }
$voiceZip = if ($NoVoice) { $null } else { Find-Pack 'Shank2-RusVoice*.zip' }
if (-not $NoHD -and -not $hdZip) { Say 'Пакет HD (Shank2-HD*.zip) не найден в packs — ставлю без HD.' 'Yellow' }
if (-not $NoVoice -and -not $voiceZip) { Say 'Пакет озвучки (Shank2-RusVoice*.zip) не найден в packs — ставлю без русской озвучки.' 'Yellow' }

# HD-текстуры требуют exe с увеличенным тайловым пулом; без HD — обычный размер тайлов
$hdInstalled = (Test-Path $marker) -and ((Get-Content $marker -Raw) -match 'HD=1')
if ($hdZip) { Install-Pack $hdZip 'HD' }
if ($voiceZip) { Install-Pack $voiceZip 'русская озвучка' }
$hd = [bool]$hdZip -or ($hdInstalled -and -not $NoHD)

# --- кооп и исправления текста (генерируются из оригинальных файлов игры)
Say 'Кооп и исправления текста...' 'Cyan'
& (Join-Path $Here 'scripts\install.ps1') -Game $Game | ForEach-Object { Say "  $_" }

# --- exe
$patch = Join-Path $Here ($(if ($hd) { 'patches\shank2_coop_hd.s2bp' } else { 'patches\shank2_coop_sd.s2bp' }))
$err = [BinPatch]::Apply((Join-Path $Game 'bin\shank2.exe'), $patch, $coopExe)
if ($err) { throw "Не удалось собрать Shank2_coop.exe: $err" }
Say "bin\Shank2_coop.exe собран ($(if ($hd) { 'HD' } else { 'без HD' }))" 'Green'

$voiceInstalled = [bool]$voiceZip -or ((Test-Path $marker) -and ((Get-Content $marker -Raw) -match 'Voice=1'))
Set-Content -Encoding UTF8 $marker "Shank 2 Co-op + HD + RU`r`nHD=$([int]$hd)`r`nVoice=$([int]$voiceInstalled)`r`nDate=$(Get-Date -Format s)"
Say ''
Say 'Готово! Запускайте игру через bin\Shank2_coop.exe (для Steam: добавьте его как стороннюю игру или замените ярлык).' 'Green'
Say 'Второй игрок: подключите второй геймпад, в меню «Кампания» выберите «2 ИГРОКА».' 'Green'
