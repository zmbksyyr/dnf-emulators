# Shared file validation and arguments only; dot-sourcing never accesses a process.
function Get-ClientResourceLauncher {
    param(
        [Parameter(Mandatory=$true)][string]$ClientRoot,
        [Parameter(Mandatory=$true)][string]$DelegateLauncher,
        [Parameter(Mandatory=$true)][string]$Project
    )
    $resourceRoot=[IO.Path]::GetFullPath($ClientRoot)
    $resourceFiles=[ordered]@{
        'DNF100ResourceLauncher.exe'='2A8BB9FE5DEECDA7FBDE74CC7D0196FF2EAAE37AC9F7CD507FAA7DFEF16A7C70';
        'DNF100ResourceLauncher.dll'='3089938AD60EF2E3B229BA1C1BABF8924E42D75D8D34AA7D6C905D1795F72BCB';
        'DNF100ResourceLauncher.deps.json'='081787B099164BA9851537E3B098743AAE5673F0D775AA828B939F5AB91178EF';
        'DNF100ResourceLauncher.runtimeconfig.json'='C230A317A54DD960BCBEB5F347F52E18DC665A26F7EFDA2159FCED9A5AC7E097'
    }
    $resourceDirectory=Join-Path $resourceRoot 'LocalTools'
    foreach($resourceName in $resourceFiles.Keys){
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
