[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Client
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$imageDir = (Get-Item -LiteralPath (Join-Path $Client 'ImagePacks2')).FullName
$prefix = '100CN-Mobile-1.2/客户端/extend/100CN管理/作品/100CN典藏MOD/npk/image/'
# Only the fourteen actor sprite packs and the icons referenced by m02g_*.equ.
$sets = 'atfighter','atgunner','atmage','atpriest','atswordman','demoniclancer',
        'fighter','gunblader','gunner','knight','mage','priest','swordman','thief','icons'
$existing = Get-ChildItem -LiteralPath $imageDir -File -Filter '*.npk'
$zip = [System.IO.Compression.ZipFile]::OpenRead((Get-Item -LiteralPath $Archive).FullName)
try {
    # Resolve the entire set before creating any file. A previous install may
    # use the reference launcher's numbered names instead of the local names.
    $plan = foreach ($set in $sets) {
        $name = "gold_$set.npk"
        $entry = $zip.GetEntry($prefix + $name)
        if ($null -eq $entry) { throw "Missing companion pack $name" }
        $target = if ($set -eq 'icons') { 'sprite_item_m02gold.NPK' } else { "000_S9A1_companion_$name" }
        $source = $entry.Open()
        try { $expected = (Get-FileHash -Algorithm SHA256 -InputStream $source).Hash }
        finally { $source.Dispose() }
        $found = $null
        foreach ($file in $existing) {
            $reserved = $file.Name -eq $target -or $file.Name -eq $name
            if (!$reserved -and $file.Length -ne $entry.Length) { continue }
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash -eq $expected) {
                $found = $file.FullName
            } elseif ($reserved) {
                throw "Different NPK already exists at $($file.FullName). No files have been installed."
            }
        }
        $path = if ($found) { $found } else { Join-Path $imageDir $target }
        [pscustomobject]@{ Entry=$entry; Path=$path; Hash=$expected; Create=($null -eq $found) }
    }
    foreach ($pack in $plan) {
        if ($pack.Create) {
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($pack.Entry, $pack.Path, $false)
        }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $pack.Path).Hash -ne $pack.Hash) {
            throw "NPK verification failed at $($pack.Path)"
        }
        [pscustomobject]@{ Created=$pack.Create; Path=$pack.Path; Bytes=$pack.Entry.Length; SHA256=$pack.Hash }
    }
} finally {
    $zip.Dispose()
}
