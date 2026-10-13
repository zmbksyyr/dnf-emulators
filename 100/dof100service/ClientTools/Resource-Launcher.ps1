# Shared file validation and arguments only; dot-sourcing never accesses a process.
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
function Get-ClientSourceBuildPackage {
    param([Parameter(Mandatory=$true)][string]$ClientRoot)
    $tools=Join-Path ([IO.Path]::GetFullPath($ClientRoot)) 'LocalTools'
    $pointer=Join-Path $tools 'source-tools.local.json'
    if(![IO.File]::Exists($pointer)){return $null}
    $selection=Get-Content -LiteralPath $pointer -Raw -Encoding UTF8 | ConvertFrom-Json
    if($selection.Schema -ne 1 -or [string]$selection.BuildId -cnotmatch '^[a-f0-9]{32}$'){throw 'Invalid client source build selection.'}
    $package=Join-Path $tools ('SourceBuilds/'+$selection.BuildId)
    $manifest=Get-Content -LiteralPath (Join-Path $package 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if($manifest.Schema -ne 1 -or $manifest.Kind -cne 'DNF100ClientTools' -or $manifest.BuildId -cne $selection.BuildId -or
        [string]$manifest.SourceDigest -cnotmatch '^[A-F0-9]{64}$' -or [string]$manifest.DelegateLauncherSHA256 -cnotmatch '^[A-F0-9]{64}$'){
        throw 'Invalid client source build manifest.'
    }
    $files=@($manifest.Files)
    if($files.Count -lt 5 -or $files.Count -gt 64){throw 'Invalid client source build file count.'}
    $seen=New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach($file in $files){
        $relative=[string]$file.Path
        if($relative -cnotmatch '^(Launcher|ResourceCompatibility)/[A-Za-z0-9_.-]+$' -or !$seen.Add($relative) -or
            [string]$file.SHA256 -cnotmatch '^[A-F0-9]{64}$' -or [long]$file.Bytes -le 0){throw 'Invalid client source build file entry.'}
        $path=Join-Path $package $relative
        if(![IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -ne [long]$file.Bytes -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $file.SHA256){throw ('Client source build file mismatch: '+$path)}
    }
    foreach($required in @('Launcher/DNF100Launcher.exe','ResourceCompatibility/DNF100ResourceLauncher.exe',
        'ResourceCompatibility/DNF100ResourceLauncher.dll','ResourceCompatibility/DNF100ResourceLauncher.deps.json',
        'ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json')){
        if(!$seen.Contains($required)){throw ('Missing client source build entry: '+$required)}
    }
    $launcherFile=@($files | Where-Object { $_.Path -ceq 'Launcher/DNF100Launcher.exe' })
    if($launcherFile.Count -ne 1 -or $launcherFile[0].SHA256 -cne $manifest.DelegateLauncherSHA256){throw 'Client source build delegate pin mismatch.'}
    return [pscustomobject]@{Root=$package;Launcher=(Join-Path $package 'Launcher/DNF100Launcher.exe');
        ResourceLauncher=(Join-Path $package 'ResourceCompatibility/DNF100ResourceLauncher.exe');Manifest=$manifest}
}
function Test-ClientDelegateLauncher {
    param([Parameter(Mandatory=$true)][string]$ClientRoot,[Parameter(Mandatory=$true)][string]$Launcher)
    if(![IO.File]::Exists($Launcher)){return $false}
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $ClientRoot
    if($sourcePackage -and [string]::Equals([IO.Path]::GetFullPath($Launcher),$sourcePackage.Launcher,[StringComparison]::OrdinalIgnoreCase)){return $true}
    return (Get-FileHash -LiteralPath $Launcher -Algorithm SHA256).Hash -eq '82726B29688FE82D2476EF68854F8984040D7EF34B87BC53849FBA04BEFC9D31'
}
function Get-ClientResourceLauncherPath {
    param([Parameter(Mandatory=$true)][string]$ClientRoot)
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $ClientRoot
    if($sourcePackage){return $sourcePackage.ResourceLauncher}
    return (Join-Path ([IO.Path]::GetFullPath($ClientRoot)) 'LocalTools/ResourceCompatibility/sound-v1/DNF100ResourceLauncher.exe')
}
function Get-ClientResourceLauncher {
    param(
        [Parameter(Mandatory=$true)][string]$ClientRoot,
        [Parameter(Mandatory=$true)][string]$DelegateLauncher,
        [Parameter(Mandatory=$true)][string]$Project
    )
    $resourceRoot=[IO.Path]::GetFullPath($ClientRoot)
    $resourceFiles=[ordered]@{
        'DNF100ResourceLauncher.exe'='5C30A1A1E37E54E1B9C9CE818DDEB5C53D4D9968B0CBA325D5682B3E7271C695';
        'DNF100ResourceLauncher.dll'='C50A9B6DA5B1BDE34373BD9714F1B5B4F3EC9D245D64F39B821920372D58A063';
        'DNF100ResourceLauncher.deps.json'='A1EDEF64812467393DACEE523161A1E6C55C83F726EEAE7FE72AF9FDAEECB8C7';
        'DNF100ResourceLauncher.runtimeconfig.json'='C230A317A54DD960BCBEB5F347F52E18DC665A26F7EFDA2159FCED9A5AC7E097'
    }
    $resourceDirectory=[IO.Path]::GetDirectoryName((Get-ClientResourceLauncherPath -ClientRoot $resourceRoot))
    $sourcePackage=Get-ClientSourceBuildPackage -ClientRoot $resourceRoot
    if($sourcePackage -and ![string]::Equals([IO.Path]::GetFullPath($DelegateLauncher),$sourcePackage.Launcher,[StringComparison]::OrdinalIgnoreCase)){
        throw 'The selected source resource build requires its paired DNF100Launcher.exe. Rebuild or select the paired launcher.'
    }
    foreach($resourceName in $(if($sourcePackage){@()}else{$resourceFiles.Keys})){
        $resourceFile=Join-Path $resourceDirectory $resourceName
        if(![IO.File]::Exists($resourceFile)){throw ('Missing resource compatibility file: '+$resourceFile)}
        if((Get-FileHash -LiteralPath $resourceFile -Algorithm SHA256).Hash -ne $resourceFiles[$resourceName]){
            throw ('Resource compatibility version mismatch: '+$resourceFile)
        }
    }
    # Windows paths cannot contain quotes. Reject them before composing the
    # ArgumentList string consumed by Windows PowerShell 5.1 Start-Process.
    $resourceArguments=@('--client-dir', $resourceRoot, '--delegate-launcher', [IO.Path]::GetFullPath($DelegateLauncher), '--project', [IO.Path]::GetFullPath($Project), '--server-verified')
    $resourceCommand=foreach($resourceValue in $resourceArguments){
        if($resourceValue.Contains('"')){throw 'Invalid quote in resource launcher path.'}
        if($resourceValue.StartsWith('--')){$resourceValue}else{'"'+($resourceValue -replace '(\\+)$','$1$1')+'"'}
    }
    return [pscustomobject]@{Path=(Join-Path $resourceDirectory 'DNF100ResourceLauncher.exe');Arguments=@($resourceCommand)}
}
