[CmdletBinding()]
param([string]$Root='', [string]$FrameworkRoot='')
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
if(!$FrameworkRoot){$FrameworkRoot=Join-Path $Root 'Server/Next'}
$resourceNext=[IO.Path]::GetFullPath($FrameworkRoot)
. (Join-Path $PSScriptRoot 'Runtime-Config.ps1')
function Resolve-Resource([string]$Value) {
    if([string]::IsNullOrWhiteSpace($Value)){throw 'Resource configuration path is missing. See Docs/Setup.md.'}
    if([IO.Path]::IsPathRooted($Value)){return [IO.Path]::GetFullPath($Value)}
    return [IO.Path]::GetFullPath((Join-Path $resourceNext $Value))
}
function Resource-SHA256([string]$Path) {
    $resourceHash=[Security.Cryptography.SHA256]::Create()
    $resourceStream=[IO.File]::OpenRead($Path)
    try {return [BitConverter]::ToString($resourceHash.ComputeHash($resourceStream)).Replace('-','')}
    finally {$resourceStream.Dispose();$resourceHash.Dispose()}
}
try {
    $resourceManifestPath=Join-Path $resourceNext 'Data/resource-manifest.json'
    if(![IO.File]::Exists($resourceManifestPath)){throw 'Missing Data/resource-manifest.json. Download the complete repository, including Server/Next/Data.'}
    $resourceManifest=[IO.File]::ReadAllText($resourceManifestPath)|ConvertFrom-Json
    $resourceNames=@('channel_info.etc','Pvf/Script.pvf','Pvf/sk.dat','Pvf/Client100Profile.json')
    if($resourceManifest.Schema -ne 1 -or @($resourceManifest.Files).Count -ne 4){throw 'Invalid bundled resource manifest.'}
    $resourceRows=@{}
    foreach($resourceRow in $resourceManifest.Files) {
        $resourceName=[string]$resourceRow.Path
        if($resourceName -notin $resourceNames -or $resourceRows.ContainsKey($resourceName) -or [long]$resourceRow.Bytes -le 0 -or [string]$resourceRow.SHA256 -notmatch '^[A-Fa-f0-9]{64}$'){throw 'Invalid bundled resource manifest entry.'}
        $resourceRows[$resourceName]=$resourceRow
    }
    $resourcePvf=Resolve-Resource ([string](Get-RuntimeValue $resourceNext 'Resources' 'Pvf'))
    $resourcePaths=@{
        'channel_info.etc'=(Resolve-Resource ([string](Get-RuntimeValue $resourceNext 'Gameplay' 'ChannelScript')))
        'Pvf/Script.pvf'=$resourcePvf
        'Pvf/sk.dat'=(Join-Path ([IO.Path]::GetDirectoryName($resourcePvf)) 'sk.dat')
        'Pvf/Client100Profile.json'=(Resolve-Resource ([string](Get-RuntimeValue $resourceNext 'Resources' 'ClientProfile')))
    }
    foreach($resourceName in $resourceNames) {
        $resourcePath=[string]$resourcePaths[$resourceName]
        if(![IO.File]::Exists($resourcePath)){throw ('Missing required resource: '+$resourcePath+'. Restore the complete repository Data folder; no old server or research files are needed.')}
        $resourceFile=[IO.FileInfo]::new($resourcePath)
        if($resourceFile.Length -le 0){throw ('Required resource is empty: '+$resourcePath)}
        $resourceDefault=[IO.Path]::GetFullPath((Join-Path $resourceNext ('Data/'+$resourceName)))
        if([string]::Equals($resourcePath,$resourceDefault,[StringComparison]::OrdinalIgnoreCase)) {
            $resourceExpected=$resourceRows[$resourceName]
            if($resourceFile.Length -ne [long]$resourceExpected.Bytes -or (Resource-SHA256 $resourcePath) -ne [string]$resourceExpected.SHA256){throw ('Bundled resource size/SHA256 mismatch: '+$resourceName+'. Restore this file from the complete repository. Do not bypass the checksum.')}
            Write-Host ('Resource OK: '+$resourceName+' ('+$resourceFile.Length+' bytes)')
        } else {Write-Host ('Custom resource present: '+$resourceName+'; Host will validate its format and required content.')}
    }
    Write-Host 'Required server resources are present. Resource profile contents were not printed.'
    exit 0
} catch {[Console]::Error.WriteLine($_.Exception.Message);exit 1}
