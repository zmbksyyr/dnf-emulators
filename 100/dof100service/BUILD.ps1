[CmdletBinding()]
param(
    [ValidateSet('Build','Check','Quick','Full','CompileRun')][string]$Mode='Build',
    [ValidateSet('Debug','Release')][string]$Configuration='Release',
    [string]$TaskBaseline='',
    [switch]$CaptureBaseline,
    [string]$EvidenceRoot=''
)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$entryRoot=[IO.Path]::GetFullPath($PSScriptRoot)
$entryNext=Join-Path $entryRoot 'Server/Next'
$entryShell=if($env:OS -eq 'Windows_NT'){Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'}else{Join-Path $PSHOME 'pwsh'}
$entryExit=1
Push-Location -LiteralPath $entryRoot
try {
    if(($TaskBaseline -or $CaptureBaseline) -and $Mode -ne 'Check'){throw 'Task baseline arguments belong to Mode Check.'}
    if($EvidenceRoot -and $Mode -ne 'Full'){throw 'External evidence belongs to Mode Full.'}
    if($Mode -eq 'Check') {
        if(!$TaskBaseline){throw 'Check requires -TaskBaseline Work/CodeCheck/<task>.json.'}
        $entryBaseline=[IO.Path]::GetFullPath($(if([IO.Path]::IsPathRooted($TaskBaseline)){$TaskBaseline}else{Join-Path $entryRoot $TaskBaseline}))
        $entryAllowed=[IO.Path]::GetFullPath((Join-Path $entryRoot 'Work'))+[IO.Path]::DirectorySeparatorChar
        $entryComparison=if($env:OS -eq 'Windows_NT'){[StringComparison]::OrdinalIgnoreCase}else{[StringComparison]::Ordinal}
        if(!$entryBaseline.StartsWith($entryAllowed,$entryComparison)){throw 'Task baseline must remain in this repository Work directory.'}
        $entryRecords=@(& git -c core.quotepath=false ls-files --cached --others --exclude-standard)
        if($LASTEXITCODE -ne 0){throw 'Check requires a Git checkout.'}
        $entryManifest=@($entryRecords | Sort-Object -Unique | ForEach-Object {
            $entryPath=Join-Path $entryRoot $_
            [ordered]@{Path=$_;Exists=[IO.File]::Exists($entryPath);SHA256=$(if([IO.File]::Exists($entryPath)){(Get-FileHash -LiteralPath $entryPath -Algorithm SHA256).Hash}else{$null})}
        })
        if($CaptureBaseline) {
            if([IO.File]::Exists($entryBaseline)){throw 'Existing task baseline will not be replaced.'}
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($entryBaseline))|Out-Null
            [IO.File]::WriteAllText($entryBaseline,(ConvertTo-Json -Depth 6 -InputObject ([ordered]@{Schema=1;SourceCommit=(@(& git rev-parse HEAD)[0]);Files=$entryManifest})),[Text.UTF8Encoding]::new($false))
            Write-Host "Captured task baseline: $TaskBaseline"
            exit 0
        }
        if(![IO.File]::Exists($entryBaseline)){throw 'Capture the task baseline before editing.'}
        $entryBefore=Get-Content -LiteralPath $entryBaseline -Raw|ConvertFrom-Json
        if($entryBefore.Schema -ne 1 -or !$entryBefore.Files){throw 'Invalid task baseline.'}
        $entryBeforePaths=@($entryBefore.Files|ForEach-Object{$_.Path+'='+$_.SHA256+'='+$_.Exists})
        $entryAfterPaths=@($entryManifest|ForEach-Object{$_.Path+'='+$_.SHA256+'='+$_.Exists})
        $entryChanged=@(Compare-Object $entryBeforePaths $entryAfterPaths).Count
        Write-Host "Check task difference records=$entryChanged; running public source scan and full basic suite."
        & python (Join-Path $entryRoot 'Tool/Check-PublicSource.py') --root $entryRoot
        if($LASTEXITCODE -ne 0){throw 'Public source boundary check failed.'}
    }
    & $entryShell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $entryNext 'BUILD.ps1') -Root $entryNext -Configuration $Configuration
    if($LASTEXITCODE -ne 0){throw "Build failed (exit=$LASTEXITCODE)."}
    if($Mode -in @('Check','Quick','Full')) {
        $entrySuite=if($Mode -eq 'Full'){'full'}else{'basic'}
        $entryArguments=@((Join-Path $entryNext ('artifacts/bin/Serve100.Tests/'+$Configuration.ToLowerInvariant()+'/Serve100.Tests.dll')),'--root',$entryNext,'--suite',$entrySuite)
        if($EvidenceRoot){$entryArguments+=@('--evidence-root',[IO.Path]::GetFullPath($EvidenceRoot))}
        & dotnet @entryArguments
        if($LASTEXITCODE -ne 0){throw "Tests failed (exit=$LASTEXITCODE)."}
    }
    $entryExit=0
}catch{[Console]::Error.WriteLine($_.Exception.Message)}finally{Pop-Location}
exit $entryExit
