param(
    [Parameter(Mandatory=$true)][ValidateSet('Capture','Embed','Verify')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$Root,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$SnapshotPath,
    [string]$SdkVersion,
    [string]$TargetFramework = 'net10.0',
    [string]$Configuration = 'Release',
    [switch]$CaptureFresh
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1')
$taskRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\','/')
$taskPathComparison = if ($env:OS -eq 'Windows_NT') { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
$taskUtf8 = New-Object Text.UTF8Encoding($false)
function File-SystemPath([string]$Path) {
    $taskAbsolutePath = [IO.Path]::GetFullPath($Path)
    if ($env:OS -ne 'Windows_NT' -or $taskAbsolutePath.StartsWith('\\?\', [StringComparison]::Ordinal)) { return $taskAbsolutePath }
    # Windows PowerShell 5.1 uses .NET Framework file APIs. Give only those APIs
    # an extended absolute path; retain ordinary paths for Git and identity data.
    if ($taskAbsolutePath.StartsWith('\\', [StringComparison]::Ordinal)) { return '\\?\UNC\' + $taskAbsolutePath.Substring(2) }
    return '\\?\' + $taskAbsolutePath
}
function Write-Utf8([string]$Path, [string]$Value) {
    $taskPath = File-SystemPath $Path
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($taskPath)) | Out-Null
    [IO.File]::WriteAllText($taskPath, $Value, $taskUtf8)
}
function Git-Lines([string[]]$Arguments) {
    $taskInfo = New-Object Diagnostics.ProcessStartInfo
    $taskInfo.FileName = 'git'
    $taskInfo.Arguments = '-C "' + $taskRoot + '" -c core.quotepath=false -c status.relativePaths=false ' + (($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ')
    $taskInfo.UseShellExecute = $false
    $taskInfo.CreateNoWindow = $true
    $taskInfo.RedirectStandardOutput = $true
    $taskInfo.RedirectStandardError = $true
    $taskInfo.StandardOutputEncoding = $taskUtf8
    $taskProcess = [Diagnostics.Process]::Start($taskInfo)
    try {
        $taskText = $taskProcess.StandardOutput.ReadToEnd()
        [void]$taskProcess.StandardError.ReadToEnd()
        $taskProcess.WaitForExit()
        if ($taskProcess.ExitCode -ne 0 -or $taskText.Length -eq 0) { return @() }
        return @($taskText.TrimEnd("`r","`n") -split '\r?\n')
    } finally { $taskProcess.Dispose() }
}
function Source-State {
    $taskGitRoot = @(Git-Lines @('rev-parse','--show-toplevel'))
    if ($taskGitRoot.Count -ne 1) {
        throw 'Build identity requires the framework directory to belong to a Git repository.'
    }
    $taskPrefix = @(Git-Lines @('rev-parse','--show-prefix'))
    $taskRepoRelativeFramework = $(if ($taskPrefix.Count -eq 1 -and $taskPrefix[0].Length -ne 0) { $taskPrefix[0].TrimEnd('/') } else { '.' })
    [string[]]$taskPaths = @(Git-Lines @('ls-files','--cached','--others','--exclude-standard','--','.'))
    [Array]::Sort($taskPaths, [StringComparer]::Ordinal)
    $taskRecords = @()
    $taskManifest = New-Object Text.StringBuilder
    foreach ($taskRelative in $taskPaths) {
        $taskAbsolute = Join-Path $taskRoot $taskRelative
        $taskResolved = [IO.Path]::GetFullPath($taskAbsolute)
        if (-not $taskResolved.StartsWith($taskRoot + [IO.Path]::DirectorySeparatorChar, $taskPathComparison)) {
            throw "Git returned a source path outside the framework scope: $taskRelative"
        }
        $taskFilePath = File-SystemPath $taskResolved
        if (-not [IO.File]::Exists($taskFilePath)) {
            $taskRecords += [ordered]@{ Path=$taskRelative.Replace('\','/'); Exists=$false; Bytes=0; Sha256=$null }
            [void]$taskManifest.Append($taskRelative.Replace('\','/')).Append("`n<DELETED>`n")
            continue
        }
        $taskHash = [Security.Cryptography.SHA256]::Create()
        $taskStream = [IO.File]::OpenRead($taskFilePath)
        try { $taskSha = [BitConverter]::ToString($taskHash.ComputeHash($taskStream)).Replace('-',''); $taskLength = $taskStream.Length }
        finally { $taskStream.Dispose(); $taskHash.Dispose() }
        $taskRecords += [ordered]@{ Path=$taskRelative.Replace('\','/'); Exists=$true; Bytes=$taskLength; Sha256=$taskSha }
        [void]$taskManifest.Append($taskRelative.Replace('\','/')).Append("`n").Append($taskSha).Append("`n")
    }
    $taskAlgorithm = [Security.Cryptography.SHA256]::Create()
    try { $taskDigest = [BitConverter]::ToString($taskAlgorithm.ComputeHash($taskUtf8.GetBytes($taskManifest.ToString()))).Replace('-','') }
    finally { $taskAlgorithm.Dispose() }
    $taskCommit = @(Git-Lines @('rev-parse','--verify','HEAD'))
    $taskTree = @(Git-Lines @('rev-parse','--verify','HEAD^{tree}'))
    $taskStatus = @(Git-Lines @('status','--porcelain=v1','--untracked-files=normal'))
    $taskFrameworkStatus = @(Git-Lines @('status','--porcelain=v1','--untracked-files=all','--','.'))
    $taskRepoDirty = ($taskCommit.Count -ne 1 -or $taskStatus.Count -ne 0)
    return [ordered]@{
        SourceCommit= $(if ($taskCommit.Count -eq 1) { $taskCommit[0] } else { $null })
        SourceTree= $(if ($taskTree.Count -eq 1) { $taskTree[0] } else { $null })
        RepoRelativeFramework=$taskRepoRelativeFramework
        RepoDirty=$taskRepoDirty
        FrameworkDirty=($taskFrameworkStatus.Count -ne 0)
        Dirty=$taskRepoDirty
        GitStatus=$taskStatus
        FrameworkGitStatus=$taskFrameworkStatus
        SourceDigest=$taskDigest
        SourceFileCount=$taskRecords.Count
        SourceFiles=$taskRecords
    }
}
function Capture-Identity([string]$Path, [string]$Boundary) {
    $taskState = Source-State
    if ([string]::IsNullOrEmpty($SdkVersion)) {
        $SdkVersion = @(& dotnet --version)[0]
        if ($LASTEXITCODE -ne 0) { throw 'Cannot determine .NET SDK version.' }
    }
    $taskIdentity = [ordered]@{
        SchemaVersion=2
        BuildId=[Guid]::NewGuid().ToString('N')
        CapturedAtUtc=[DateTimeOffset]::UtcNow.ToString('o')
        SourceBoundary=$Boundary
        SourceCommit=$taskState.SourceCommit
        SourceTree=$taskState.SourceTree
        RepoRelativeFramework=$taskState.RepoRelativeFramework
        RepoDirty=$taskState.RepoDirty
        FrameworkDirty=$taskState.FrameworkDirty
        Dirty=$taskState.Dirty
        GitStatus=$taskState.GitStatus
        FrameworkGitStatus=$taskState.FrameworkGitStatus
        SourceDigestScope='FrameworkFiles'
        SourceDigest=$taskState.SourceDigest
        SourceFileCount=$taskState.SourceFileCount
        SdkVersion=$SdkVersion
        TargetFramework=$TargetFramework
        Configuration=$Configuration
        SourceFiles=$taskState.SourceFiles
    }
    Write-Utf8 $Path ($taskIdentity | ConvertTo-Json -Depth 8)
}
function Assert-Frozen($Identity, $Current) {
    if ($Identity.SchemaVersion -ne 2) { throw 'Build identity schema changed; rebuild with the current tool.' }
    if ($Identity.SourceCommit -ne $Current.SourceCommit -or $Identity.SourceTree -ne $Current.SourceTree) {
        throw 'Repository commit identity changed during compilation. Rebuild from a stable commit.'
    }
    if ($Identity.RepoRelativeFramework -ne $Current.RepoRelativeFramework -or $Identity.SourceDigest -ne $Current.SourceDigest -or $Identity.FrameworkDirty -ne $Current.FrameworkDirty) {
        throw 'Framework source changed during compilation. Discard this build and rebuild.'
    }
    if ($Identity.RepoDirty -ne $Current.RepoDirty) {
        throw 'Repository dirty state changed during compilation; the captured repository status is no longer accurate. Rebuild.'
    }
}
try {
    if ($Mode -eq 'Capture') {
        Capture-Identity $Output 'FrozenBeforeSolutionBuild'
    } elseif ($Mode -eq 'Embed') {
        if ($CaptureFresh) { Capture-Identity $SnapshotPath 'CapturedBeforeTestCompilation' }
        $taskJson = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath))
        $taskIdentity = $taskJson | ConvertFrom-Json
        $taskCurrent = Source-State
        Assert-Frozen $taskIdentity $taskCurrent
        if ($taskIdentity.SdkVersion -ne $SdkVersion -or $taskIdentity.TargetFramework -ne $TargetFramework -or $taskIdentity.Configuration -ne $Configuration) {
            throw 'Captured SDK/framework/configuration does not match the test compiler.'
        }
        $taskCode = 'namespace Serve100.Tests; internal static class CompiledBuildIdentity { internal const string Json = @"' + $taskJson.Replace('"','""') + '"; }'
        Write-Utf8 $Output $taskCode
    } else {
        $taskIdentity = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath)) | ConvertFrom-Json
        $taskCurrent = Source-State
        Assert-Frozen $taskIdentity $taskCurrent
        $taskReceipt = [ordered]@{ SchemaVersion=2; BuildId=$taskIdentity.BuildId; SourceDigest=$taskIdentity.SourceDigest; SourceCommit=$taskIdentity.SourceCommit; SourceTree=$taskIdentity.SourceTree; RepoRelativeFramework=$taskIdentity.RepoRelativeFramework; RepoDirty=$taskIdentity.RepoDirty; FrameworkDirty=$taskIdentity.FrameworkDirty; Dirty=$taskIdentity.Dirty; RepositoryCommitVerified=$true; FrameworkSourceVerified=$true; VerifiedAfterBuild=$true; VerifiedAtUtc=[DateTimeOffset]::UtcNow.ToString('o') }
        Write-Utf8 $Output ($taskReceipt | ConvertTo-Json)
    }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
