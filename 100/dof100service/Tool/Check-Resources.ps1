[CmdletBinding()]
param([string]$Root='', [string]$FrameworkRoot='')
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
if(!$FrameworkRoot){$FrameworkRoot=Join-Path $Root 'Server'}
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
function Resource-SampleSHA256([string]$Path) {
    $resourceStream=[IO.File]::Open($Path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
    $resourceHash=[Security.Cryptography.SHA256]::Create()
    $resourceSample=New-Object IO.MemoryStream
    try {
        $resourceLength=$resourceStream.Length
        if($resourceLength -le 0){throw 'Required Script.pvf is empty.'}
        $resourceLengthBytes=[BitConverter]::GetBytes([long]$resourceLength)
        $resourceSample.Write($resourceLengthBytes,0,$resourceLengthBytes.Length)
        $resourceBlock=65536
        $resourceOffsets=@(0,[Math]::Max(0,[long]($resourceLength/4)-[long]($resourceBlock/2)),
            [Math]::Max(0,[long]($resourceLength/2)-[long]($resourceBlock/2)),
            [Math]::Max(0,[long]($resourceLength*3/4)-[long]($resourceBlock/2)),
            [Math]::Max(0,[long]($resourceLength-$resourceBlock))) | Select-Object -Unique
        $resourceBuffer=New-Object byte[] $resourceBlock
        foreach($resourceOffset in $resourceOffsets) {
            [void]$resourceStream.Seek([long]$resourceOffset,[IO.SeekOrigin]::Begin)
            $resourceWant=[int][Math]::Min($resourceBlock,$resourceLength-[long]$resourceOffset)
            $resourceRead=0
            while($resourceRead -lt $resourceWant) {
                $resourceCount=$resourceStream.Read($resourceBuffer,$resourceRead,$resourceWant-$resourceRead)
                if($resourceCount -le 0){throw 'PVF changed during startup identity check.'}
                $resourceRead+=$resourceCount
            }
            $resourceSample.Write($resourceBuffer,0,$resourceWant)
        }
        if($resourceStream.Length -ne $resourceLength){throw 'PVF changed during startup identity check.'}
        return [BitConverter]::ToString($resourceHash.ComputeHash($resourceSample.ToArray())).Replace('-','')
    } finally {$resourceStream.Dispose();$resourceHash.Dispose();$resourceSample.Dispose()}
}
try {
    $resourceManifestPath=Join-Path $resourceNext 'Data/resource-manifest.json'
    if(![IO.File]::Exists($resourceManifestPath)){throw 'Missing Data/resource-manifest.json. Download the complete repository, including Server/Data.'}
    $resourceManifest=[IO.File]::ReadAllText($resourceManifestPath)|ConvertFrom-Json
    $resourceNames=@('channel_info.etc','Pvf/Script.pvf','Pvf/sk.dat','Pvf/Client100Profile.json')
    if($resourceManifest.Schema -ne 1 -or @($resourceManifest.Files).Count -ne 4){throw 'Invalid runtime resource manifest.'}
    $resourceRows=@{}
    foreach($resourceRow in $resourceManifest.Files) {
        $resourceName=[string]$resourceRow.Path
        if($resourceName -notin $resourceNames -or $resourceRows.ContainsKey($resourceName) -or [long]$resourceRow.Bytes -le 0 -or [string]$resourceRow.SHA256 -notmatch '^[A-Fa-f0-9]{64}$'){throw 'Invalid runtime resource manifest entry.'}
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
        if(![IO.File]::Exists($resourcePath)) {
            $resourceHelp=if($resourceName -eq 'Pvf/Script.pvf'){'Supply your matching client Script.pvf locally. PVF is not distributed through Git. See Docs/Setup.md.'}else{'Restore this bundled file from the repository Data folder.'}
            throw ('Missing required resource: '+$resourcePath+'. '+$resourceHelp)
        }
        $resourceFile=[IO.FileInfo]::new($resourcePath)
        if($resourceFile.Length -le 0){throw ('Required resource is empty: '+$resourcePath)}
        if($resourceName -eq 'Pvf/Script.pvf') {
            $resourceExpectedPvf=[string](Get-RuntimeValue $resourceNext 'Resources' 'PvfSha256')
            $resourceIdentityMode=[string](Get-RuntimeValue $resourceNext 'Resources' 'PvfIdentityMode')
            if([string]::IsNullOrWhiteSpace($resourceIdentityMode)){$resourceIdentityMode='fast'}
            $resourceIdentityMode=$resourceIdentityMode.Trim().ToLowerInvariant()
            if($resourceIdentityMode -notin @('fast','strict')){throw 'Resources:PvfIdentityMode must be fast or strict.'}
            $resourcePreparationMode=[string](Get-RuntimeValue $resourceNext 'Resources' 'PvfPreparationMode')
            if([string]::IsNullOrWhiteSpace($resourcePreparationMode)){$resourcePreparationMode='lazy'}
            $resourcePreparationMode=$resourcePreparationMode.Trim().ToLowerInvariant()
            if($resourcePreparationMode -notin @('lazy','full')){throw 'Resources:PvfPreparationMode must be lazy or full.'}
            $resourceStrict=$resourceIdentityMode -eq 'strict' -or ![string]::IsNullOrWhiteSpace($resourceExpectedPvf)
            $resourcePvfHash=if($resourceStrict){Resource-SHA256 $resourcePath}else{Resource-SampleSHA256 $resourcePath}
            if(![string]::IsNullOrWhiteSpace($resourceExpectedPvf)) {
                $resourceExpectedPvf=$resourceExpectedPvf.Trim()
                if($resourceExpectedPvf -notmatch '^[A-Fa-f0-9]{64}$'){throw 'Resources:PvfSha256 must be a complete SHA256 or omitted.'}
                if($resourcePvfHash -ne $resourceExpectedPvf){throw 'Server PVF SHA256 differs from Resources:PvfSha256; check the intended local resource.'}
            }
            $resourceClientDirectory=[string](Get-RuntimeValue $resourceNext 'Gameplay' 'ClientDirectory')
            if(![string]::IsNullOrWhiteSpace($resourceClientDirectory)) {
                $resourceClientPvf=Join-Path (Resolve-Resource $resourceClientDirectory) 'Script.pvf'
                if(![IO.File]::Exists($resourceClientPvf)){throw 'Configured client Script.pvf is missing; check Gameplay:ClientDirectory.'}
                $resourceClientHash=if($resourceStrict){Resource-SHA256 $resourceClientPvf}else{Resource-SampleSHA256 $resourceClientPvf}
                if(([IO.FileInfo]::new($resourceClientPvf)).Length -ne $resourceFile.Length -or $resourceClientHash -ne $resourcePvfHash) {
                    throw 'Client and server Script.pvf resource identity differs; synchronize the intended files and restart both.'
                }
            }
            Write-Host ('Local PVF verified: '+$resourceName+' ('+$resourceFile.Length+' bytes) '+$(if($resourceStrict){'SHA256='}else{'Sample='})+$resourcePvfHash+' IdentityMode='+$resourceIdentityMode+' PreparationMode='+$resourcePreparationMode)
            continue
        }
        $resourceDefault=[IO.Path]::GetFullPath((Join-Path $resourceNext ('Data/'+$resourceName)))
        if([string]::Equals($resourcePath,$resourceDefault,[StringComparison]::OrdinalIgnoreCase)) {
            $resourceExpected=$resourceRows[$resourceName]
            if($resourceFile.Length -ne [long]$resourceExpected.Bytes -or (Resource-SHA256 $resourcePath) -ne [string]$resourceExpected.SHA256) {
                $resourceHelp=if($resourceName -eq 'Pvf/Script.pvf'){'Supply the matching local PVF recorded in Data/resource-manifest.json.'}else{'Restore this file from the repository.'}
                throw ('Resource size/SHA256 mismatch: '+$resourceName+'. '+$resourceHelp+' Do not bypass the checksum.')
            }
            Write-Host ('Resource OK: '+$resourceName+' ('+$resourceFile.Length+' bytes)')
        } else {Write-Host ('Custom resource present: '+$resourceName+'; Host will validate its format and required content.')}
    }
    Write-Host 'Required server resources are present. Resource profile contents were not printed.'
    exit 0
} catch {[Console]::Error.WriteLine($_.Exception.Message);exit 1}
