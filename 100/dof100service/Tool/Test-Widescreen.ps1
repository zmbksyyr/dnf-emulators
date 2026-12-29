[CmdletBinding()]
param([Alias('AssemblyPath')][string]$LoginExe)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (!$LoginExe) { $LoginExe = Join-Path $root 'dist\Console\登录器模板\DNF100登录器.exe' }
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $LoginExe).Path)
$apply = $assembly.GetType('Dnf100.Widescreen', $true).GetMethod('Apply')
if ($apply.GetParameters().Length -ne 5) { throw 'Rebuild the login executable with the one-time widescreen option.' }

# Always pass an explicit synthetic config and client directory, including on restore.
$client = Join-Path $root ('Work\WidescreenTests\' + [Guid]::NewGuid().ToString('N'))
$cfg = Join-Path $client 'DNF.cfg'
$folder = Join-Path $client 'ClientEnhancement'
$flag = Join-Path $folder 'true_widescreen.txt'
$latin = [Text.Encoding]::GetEncoding(28591)

function New-ScreenConfig([string]$Tuple) {
    $mode, $original, $width, $height = $Tuple.Split(',')
    return "[DNF COMMON]`r`nCONFIG_COMMON_SCREEN_MODE=$mode`r`nCONFIG_ORG_SCREEN_MODE=$original`r`n" +
           "CONFIG_COMMON_RESIZE_WIDTH=$width`r`nCONFIG_COMMON_RESIZE_HEIGHT=$height`r`n" +
           "OTHER=$([char]0xB0)$([char]0xB1)`r`n[OTHER]`r`nCONFIG_COMMON_SCREEN_MODE=99`r`n"
}

function Assert-Screen([string]$Case, [bool]$On, [string]$Saved, [bool]$SwitchToWide,
                       [string]$ExpectedConfig, [string]$ExpectedSaved) {
    # Windows PowerShell wraps Join-Path output in PSObject. Reflection needs raw strings.
    $result = $apply.Invoke($null, [object[]]@([string]$client, $On, $Saved, [string]$cfg, $SwitchToWide))
    if ($result -cne $ExpectedSaved) { throw "$Case returned '$result', expected '$ExpectedSaved'" }
    $actual = $latin.GetString([IO.File]::ReadAllBytes($cfg))
    if (!$actual.Equals((New-ScreenConfig $ExpectedConfig))) { throw "$Case changed DNF.cfg unexpectedly" }
    if ($On -and [IO.File]::ReadAllText($flag).Trim() -ne '1') { throw "$Case did not enable widescreen" }
}

$wide = '13,13,1067,600'
$small = '23,23,960,600'
$large = '15,15,1600,900'
[void][IO.Directory]::CreateDirectory($folder)
try {
    foreach ($choice in @('3,3,800,600', $small, '24,24,1280,800', '14,14,1280,720', $large)) {
        [IO.File]::WriteAllText($cfg, (New-ScreenConfig $choice), $latin)
        Assert-Screen "Default $choice" $true '' $false $choice ''
        Assert-Screen "Relog $choice" $true $small $false $choice ''
        Assert-Screen "Disable after user change $choice" $false $small $false $choice ''
    }
    Assert-Screen 'Enable on existing 16:9' $true '' $true $large ''
    [IO.File]::WriteAllText($cfg, (New-ScreenConfig $small), $latin)
    Assert-Screen 'Manual enable' $true '' $true $wide $small
    Assert-Screen 'Relog with preset' $true $small $false $wide $small
    Assert-Screen 'Restore on disable' $false $small $false $small ''
    # The player switched back to 960x600 after a previous automatic 1067x600 launch.
    Assert-Screen 'Keep saved 960x600 with legacy ScreenBefore' $true $small $false $small ''
    Assert-Screen 'Keep saved 960x600 on the next login' $true '' $false $small ''
    Write-Output 'PASS: widescreen launch, relog, manual enable and restore'
} finally {
    [IO.File]::Delete($cfg)
    [IO.File]::Delete($flag)
    [IO.Directory]::Delete($folder)
    [IO.Directory]::Delete($client)
}
