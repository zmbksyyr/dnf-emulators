#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Bin='Server/artifacts/bin/Serve100.Tests/release',
    [string]$PvfRoot='dist/Server/Data/Pvf',
    [string]$Output='Work/drawing-catalog.csv',
    [switch]$Strict
)
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $binPath=(Resolve-Path -LiteralPath $Bin).Path
    $data=(Resolve-Path -LiteralPath $PvfRoot).Path
    foreach($module in 'Protocol','Game','Infrastructure') {
        [void][Reflection.Assembly]::LoadFrom((Join-Path $binPath "Serve100.$module.dll"))
    }
    [Serve100.Game.ResourcePins]::Strict=$Strict.IsPresent
    $pvf=[Serve100.Infrastructure.Resources.PvfResourceProvider]::new(
        (Join-Path $data 'Script.pvf'),(Join-Path $data 'Client100Profile.json'))
    try {
        $items=[Serve100.Infrastructure.Resources.LocalPvfItemTemplates]::new($pvf)
        $items.PrepareDrawings()
        $rows=$items.DrawingCatalog
        if(!$rows.Count){throw '没有识别到设计图，请检查本版资源。'}
        $file=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
        $rows | ForEach-Object {
            $recipe=$items.DrawingRecipe($_.Paper)
            [pscustomobject]@{
                Paper=$_.Paper
                Status=$_.Status
                Detail=$_.Detail
                Product=$_.Product
                Count=$recipe.ProductCount
                Donor=$recipe.Source
                Cost=($recipe.Materials | ForEach-Object { if($_){"$($_.Item1)*$($_.Item2)"} }) -join ' '
                Rate=$recipe.SuccessRate
                Refund=($recipe.Failure | ForEach-Object { if($_){"$($_.Item1)*$($_.Item2)"} }) -join ' '
                Level=$recipe.MinimumLevel
                Profession=$recipe.Profession
                Skill=$recipe.MakingLevel
            }
        } | Export-Csv -LiteralPath $file -NoTypeInformation -Encoding utf8BOM
        $rows | Group-Object Status | Sort-Object Name | Format-Table Name,Count
        Write-Output "PVF=$($rows.Count) Strict=$($Strict.IsPresent) CSV=$file"
        if($rows.Status -contains 'invalid'){throw '存在无法解析的图纸，请检查 CSV 中的 invalid 行。'}
    } finally { $pvf.Dispose() }
} finally { Pop-Location }
