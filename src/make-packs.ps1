# Builds the release packs from a finished game folder (the author's working copy) by comparing it with an
# untouched install: Shank2-HD.zip (upscaled .tex / .zip textures) and Shank2-RusVoice.zip (FSB banks + Bink movies).
# Files the installer generates itself (.lua, .chui, .fnt, the exe) are not packed.
param(
    [Parameter(Mandatory = $true)][string]$Built,
    [Parameter(Mandatory = $true)][string]$Pristine,
    [Parameter(Mandatory = $true)][string]$Out
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
New-Item -ItemType Directory -Force $Out | Out-Null
$hd = New-Object System.Collections.Generic.List[string]; $voice = New-Object System.Collections.Generic.List[string]
foreach ($f in Get-ChildItem $Built -Recurse -File) {
    if ($f.Name -like '*.orig') { continue }
    $ext = $f.Extension.ToLower()
    if ($ext -notin '.tex', '.zip', '.bik', '.fsb') { continue }
    $rel = $f.FullName.Substring($Built.TrimEnd('\').Length + 1)
    $p = Join-Path $Pristine $rel
    if ((Test-Path $p) -and (Get-Item $p).Length -eq $f.Length -and (Get-FileHash $p -A MD5).Hash -eq (Get-FileHash $f.FullName -A MD5).Hash) { continue }
    if ($rel -like '*boot_logos*') { continue }                 # voice studio logo is not shipped
    if ($ext -in '.bik', '.fsb') { $voice.Add($rel) } else { $hd.Add($rel) }
}
function New-Pack($name, $list) {
    $zip = Join-Path $Out $name
    if (Test-Path $zip) { Remove-Item $zip }
    $z = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($rel in $list) {
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, (Join-Path $Built $rel), ($rel -replace '\\', '/'), [IO.Compression.CompressionLevel]::Optimal)
        }
    } finally { $z.Dispose() }
    '{0}: {1} files, {2:N0} MB' -f $name, $list.Count, ((Get-Item $zip).Length / 1MB)
}
New-Pack 'Shank2-HD.zip' $hd
New-Pack 'Shank2-RusVoice.zip' $voice
