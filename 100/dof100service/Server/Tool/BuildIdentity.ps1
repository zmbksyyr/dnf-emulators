param(
    [Parameter(Mandatory=$true)][ValidateSet('Capture','Embed','Verify','Probe','Reuse')][string]$Mode,
    [Parameter(Mandatory=$true)][string]$Root,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$SnapshotPath,
    [string]$SdkVersion,
    [string]$TargetFramework = 'net10.0',
    [string]$Configuration = 'Release',
    [switch]$CaptureFresh,
    [string]$RequestPath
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
    try { $taskProcess = [Diagnostics.Process]::Start($taskInfo) } catch { return @() }
    try {
        $taskText = $taskProcess.StandardOutput.ReadToEnd()
        [void]$taskProcess.StandardError.ReadToEnd()
        $taskProcess.WaitForExit()
        if ($taskProcess.ExitCode -ne 0 -or $taskText.Length -eq 0) { return @() }
        return @($taskText.TrimEnd("`r","`n") -split '\r?\n')
    } catch { return @() } finally { $taskProcess.Dispose() }
}
function Fallback-Excluded([string]$Relative, [bool]$IsDirectory) {
    $taskRel = $Relative.Replace('\','/')
    $taskSegments = $taskRel.Split('/')
    $taskDirs = if ($IsDirectory) { $taskSegments } elseif ($taskSegments.Length -gt 1) { $taskSegments[0..($taskSegments.Length-2)] } else { @() }
    foreach ($taskSegment in @($taskDirs)) {
        if ($taskSegment -in @('.git','artifacts','runtime','bin','obj','Work','dist','.vs','__pycache__','Handoff','LocalTools','client-start','client','node_modules') -or $taskSegment -like 'private-*') { return $true }
    }
    if ($IsDirectory) { return $false }
    # Without Git, mirror the tracked/untracked source boundary this repository
    # uses: Data keeps only the manifest and the three bundled runtime inputs,
    # local config/PVF/databases/logs and build outputs stay out of the digest.
    if ($taskRel -match '^Data/') {
        return -not ($taskRel -in @('Data/README.md','Data/resource-manifest.json','Data/channel_info.etc','Data/Pvf/sk.dat','Data/Pvf/Client100Profile.json'))
    }
    if ($taskRel -match '(^|/)config/local\.json$' -or $taskRel -match '\.local\.json$') { return $true }
    if ($taskRel -match '(^|/)(Client100Profile\.json|sk\.dat)$') { return $true }
    if ($taskRel -match '\.(db|db-shm|db-wal|db3|db3-.*|sqlite|sqlite-.*|sqlite3|sqlite3-.*|log|pcap|pcapng|dmp|dump|etl|zip|7z|bundle|pem|key|exe|dll|pdb|npk|pvf|user)$') { return $true }
    return $false
}
function Collect-FallbackFiles([string]$Directory, [string]$Relative) {
    $taskResult = New-Object 'Collections.Generic.List[string]'
    foreach ($taskEntry in [IO.Directory]::EnumerateFileSystemEntries((File-SystemPath $Directory), '*', [IO.SearchOption]::TopDirectoryOnly)) {
        $taskName = [IO.Path]::GetFileName($taskEntry)
        $taskRelative = if ($Relative.Length -eq 0) { $taskName } else { $Relative + '/' + $taskName }
        $taskIsDirectory = [IO.Directory]::Exists($taskEntry)
        if (Fallback-Excluded $taskRelative $taskIsDirectory) { continue }
        if ($taskIsDirectory) {
            foreach ($taskChild in (Collect-FallbackFiles $taskEntry $taskRelative)) { $taskResult.Add($taskChild) }
        } else {
            $taskResult.Add($taskRelative)
        }
    }
    return $taskResult.ToArray()
}
function File-State {
    # Git is optional for players. Outside a readable Git checkout there is no
    # commit/tree or porcelain status to record, so the same content manifest the
    # Git path hashes for tracked/untracked files is built by walking the
    # framework directory, and the repo is marked dirty/unknown.
    $taskPaths = @(Collect-FallbackFiles $taskRoot '')
    [Array]::Sort($taskPaths, [StringComparer]::Ordinal)
    $taskRecords = @()
    $taskManifest = New-Object Text.StringBuilder
    foreach ($taskRelative in $taskPaths) {
        $taskRecord = File-Record $taskRelative (Join-Path $taskRoot $taskRelative)
        $taskRecords += $taskRecord
        [void]$taskManifest.Append($taskRelative).Append("`n").Append($taskRecord.Sha256).Append("`n")
    }
    $taskAlgorithm = [Security.Cryptography.SHA256]::Create()
    try { $taskDigest = [BitConverter]::ToString($taskAlgorithm.ComputeHash($taskUtf8.GetBytes($taskManifest.ToString()))).Replace('-','') }
    finally { $taskAlgorithm.Dispose() }
    return [ordered]@{
        SourceCommit=$null
        SourceTree=$null
        RepoRelativeFramework='.'
        RepoDirty=$true
        FrameworkDirty=$true
        Dirty=$true
        GitStatus=@()
        FrameworkGitStatus=@()
        SourceDigest=$taskDigest
        SourceFileCount=$taskRecords.Count
        SourceFiles=$taskRecords
    }
}
function Source-State([switch]$FilesOnly) {
    if ($FilesOnly) { return File-State }
    $taskGitRoot = @(Git-Lines @('rev-parse','--show-toplevel'))
    if ($taskGitRoot.Count -ne 1) {
        return File-State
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
function File-Record([string]$Relative, [string]$Absolute) {
    $taskPath = File-SystemPath $Absolute
    if (![IO.File]::Exists($taskPath)) { return [ordered]@{Path=$Relative; Exists=$false; Bytes=0; Sha256=$null} }
    $taskHash = [Security.Cryptography.SHA256]::Create()
    $taskStream = [IO.File]::OpenRead($taskPath)
    try { return [ordered]@{Path=$Relative; Exists=$true; Bytes=$taskStream.Length; Sha256=[BitConverter]::ToString($taskHash.ComputeHash($taskStream)).Replace('-','')} }
    finally { $taskStream.Dispose(); $taskHash.Dispose() }
}
function Records-Digest($Records) {
    $taskManifest = ($Records | ForEach-Object { $_.Path+"`n"+$_.Exists+"`n"+$_.Bytes+"`n"+$_.Sha256+"`n" }) -join ''
    $taskAlgorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($taskAlgorithm.ComputeHash($taskUtf8.GetBytes($taskManifest))).Replace('-','') }
    finally { $taskAlgorithm.Dispose() }
}
function Build-Inputs {
    # Git's framework manifest remains the original schema-2 boundary. Also
    # inspect physical compile directories so ignored source/content cannot be
    # changed unnoticed, and include inherited SDK/NuGet/MSBuild settings.
    $taskPaths = New-Object 'Collections.Generic.Dictionary[string,string]' ([StringComparer]::Ordinal)
    foreach ($taskDirectory in @('src','tests')) {
        $taskDirectoryPath = Join-Path $taskRoot $taskDirectory
        if (![IO.Directory]::Exists($taskDirectoryPath)) { continue }
        foreach ($taskPath in [IO.Directory]::EnumerateFiles((File-SystemPath $taskDirectoryPath),'*',[IO.SearchOption]::AllDirectories)) {
            $taskNormalPath = $taskPath
            if ($taskNormalPath.StartsWith('\\?\UNC\')) { $taskNormalPath = '\\'+$taskNormalPath.Substring(8) }
            elseif ($taskNormalPath.StartsWith('\\?\')) { $taskNormalPath = $taskNormalPath.Substring(4) }
            $taskRelative = $taskNormalPath.Substring($taskRoot.Length+1).Replace('\','/')
            if ($taskRelative -match '(^|/)(bin|obj|artifacts)(/|$)') { continue }
            $taskPaths[$taskRelative] = $taskNormalPath
        }
    }
    $taskAncestor = $taskRoot
    $taskDepth = 0
    while ($taskAncestor) {
        foreach ($taskName in @('global.json','NuGet.Config','nuget.config','Directory.Build.props','Directory.Build.targets','Directory.Build.rsp','Directory.Packages.props','Directory.Packages.targets','.editorconfig')) {
            $taskRelative = ('../' * $taskDepth) + $taskName
            $taskPaths[$taskRelative] = Join-Path $taskAncestor $taskName
        }
        $taskParent = [IO.Directory]::GetParent($taskAncestor)
        $taskAncestor = if ($null -eq $taskParent) { $null } else { $taskParent.FullName }
        $taskDepth++
    }
    $taskRecords = @($taskPaths.Keys | Sort-Object -CaseSensitive | ForEach-Object { File-Record $_ $taskPaths[$_] })
    return [ordered]@{Digest=(Records-Digest $taskRecords); Files=$taskRecords}
}
function Artifact-State([string]$BuildConfiguration) {
    $taskRecords = @()
    foreach ($taskProject in @('Serve100.Tests','Serve100.Host')) {
        $taskDirectory = Join-Path $taskRoot ('artifacts/bin/'+$taskProject+'/'+$BuildConfiguration.ToLowerInvariant())
        if (![IO.Directory]::Exists($taskDirectory)) { throw "Build artifact directory missing: $taskProject" }
        $taskRequired = @('Serve100.Host.dll','Serve100.Protocol.dll','Serve100.Game.dll','Serve100.Infrastructure.dll',
            'Serve100.Host.deps.json','Serve100.Host.runtimeconfig.json')
        if ($taskProject -eq 'Serve100.Tests') { $taskRequired += @('Serve100.Tests.dll','Serve100.Tests.deps.json','Serve100.Tests.runtimeconfig.json') }
        foreach ($taskName in $taskRequired) {
            if (![IO.File]::Exists((File-SystemPath (Join-Path $taskDirectory $taskName)))) { throw "Required build artifact missing: $taskProject/$taskName" }
        }
        foreach ($taskFile in Get-ChildItem -LiteralPath $taskDirectory -File -Recurse | Sort-Object FullName) {
            $taskRelative = $taskFile.FullName.Substring($taskRoot.Length+1).Replace('\','/')
            if ($taskFile.Name -eq 'build-verified.json' -or $taskFile.Name -like 'execution-receipt*.json') { continue }
            $taskRecords += File-Record $taskRelative $taskFile.FullName
        }
    }
    return [ordered]@{Digest=(Records-Digest $taskRecords); Files=$taskRecords}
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
        BuildInputs=(Build-Inputs)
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
    if ($Identity.BuildInputs -and $Identity.BuildInputs.Digest -ne (Build-Inputs).Digest) {
        throw 'Compilation inputs changed during compilation. Discard this build and rebuild.'
    }
}
try {
    if ($Mode -eq 'Capture') {
        Capture-Identity $Output 'FrozenBeforeSolutionBuild'
    } elseif ($Mode -eq 'Embed') {
        if ($CaptureFresh) { Capture-Identity $SnapshotPath 'CapturedBeforeTestCompilation' }
        $taskJson = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath))
        $taskIdentity = $taskJson | ConvertFrom-Json
        $taskCurrent = Source-State -FilesOnly:($taskIdentity.RepoRelativeFramework -eq '.')
        Assert-Frozen $taskIdentity $taskCurrent
        if ($taskIdentity.SdkVersion -ne $SdkVersion -or $taskIdentity.TargetFramework -ne $TargetFramework -or $taskIdentity.Configuration -ne $Configuration) {
            throw 'Captured SDK/framework/configuration does not match the test compiler.'
        }
        $taskCode = 'namespace Serve100.Tests; internal static class CompiledBuildIdentity { internal const string Json = @"' + $taskJson.Replace('"','""') + '"; }'
        Write-Utf8 $Output $taskCode
    } elseif ($Mode -eq 'Verify') {
        $taskIdentity = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath)) | ConvertFrom-Json
        $taskCurrent = Source-State -FilesOnly:($taskIdentity.RepoRelativeFramework -eq '.')
        Assert-Frozen $taskIdentity $taskCurrent
        $taskReceipt = [ordered]@{ SchemaVersion=2; BuildId=$taskIdentity.BuildId; SourceDigest=$taskIdentity.SourceDigest; SourceCommit=$taskIdentity.SourceCommit; SourceTree=$taskIdentity.SourceTree; RepoRelativeFramework=$taskIdentity.RepoRelativeFramework; RepoDirty=$taskIdentity.RepoDirty; FrameworkDirty=$taskIdentity.FrameworkDirty; Dirty=$taskIdentity.Dirty; RepositoryCommitVerified=$true; FrameworkSourceVerified=$true; VerifiedAfterBuild=$true; VerifiedAtUtc=[DateTimeOffset]::UtcNow.ToString('o') }
        # Synthetic Source-State fixtures have no actual solution artifacts;
        # real builds record every delivered output, including native/runtime
        # dependencies and fixtures, rather than just the five main DLLs.
        if ([IO.File]::Exists((File-SystemPath (Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/'+$taskIdentity.Configuration.ToLowerInvariant()+'/Serve100.Tests.dll'))))) {
            $taskReceipt.Artifacts = Artifact-State $taskIdentity.Configuration
        }
        Write-Utf8 $Output ($taskReceipt | ConvertTo-Json -Depth 8)
    } else {
        $taskIdentity = [IO.File]::ReadAllText((File-SystemPath $SnapshotPath)) | ConvertFrom-Json
        if ($taskIdentity.SchemaVersion -ne 2 -or !$taskIdentity.BuildInputs) { throw 'Build reuse metadata missing; a fresh build is required.' }
        if ([string]::IsNullOrEmpty($SdkVersion)) {
            $SdkVersion = @(& dotnet --version)[0]
            if ($LASTEXITCODE -ne 0) { throw 'Cannot determine .NET SDK version.' }
        }
        $taskCurrent = Source-State -FilesOnly:($taskIdentity.RepoRelativeFramework -eq '.')
        if ($taskIdentity.SourceDigest -ne $taskCurrent.SourceDigest -or $taskIdentity.RepoRelativeFramework -ne $taskCurrent.RepoRelativeFramework) {
            throw 'Framework source differs from the existing build.'
        }
        if ($taskIdentity.SdkVersion -ne $SdkVersion -or $taskIdentity.TargetFramework -ne $TargetFramework -or $taskIdentity.Configuration -ne $Configuration -or $taskIdentity.BuildInputs.Digest -ne (Build-Inputs).Digest) {
            throw 'SDK, configuration or compilation inputs differ from the existing build.'
        }
        $taskVerifiedPath = Join-Path $taskRoot ('artifacts/bin/Serve100.Tests/'+$Configuration.ToLowerInvariant()+'/build-verified.json')
        $taskVerified = [IO.File]::ReadAllText((File-SystemPath $taskVerifiedPath)) | ConvertFrom-Json
        if ($taskVerified.SchemaVersion -ne 2 -or !$taskVerified.VerifiedAfterBuild -or !$taskVerified.RepositoryCommitVerified -or !$taskVerified.FrameworkSourceVerified -or !$taskVerified.Artifacts) {
            throw 'Build artifact verification receipt missing; rebuild.'
        }
        foreach ($taskProperty in @('BuildId','SourceDigest','SourceCommit','SourceTree','RepoRelativeFramework','RepoDirty','FrameworkDirty')) {
            if ($taskIdentity.$taskProperty -ne $taskVerified.$taskProperty) { throw 'Build verification receipt does not match the captured compilation identity.' }
        }
        $taskArtifacts = Artifact-State $Configuration
        if ($taskVerified.Artifacts.Digest -ne (Records-Digest $taskVerified.Artifacts.Files) -or $taskVerified.Artifacts.Digest -ne $taskArtifacts.Digest) {
            throw 'Build artifacts are missing, modified or corrupt; rebuild.'
        }
        $taskRequest = if ($RequestPath) { [IO.File]::ReadAllText((File-SystemPath $RequestPath)) | ConvertFrom-Json } else { $null }
        $taskExecution = [ordered]@{
            SchemaVersion=1; RequestedAtUtc=[DateTimeOffset]::UtcNow.ToString('o'); BuildReused=($Mode -eq 'Reuse')
            BuildId=$taskIdentity.BuildId; CompiledSourceCommit=$taskIdentity.SourceCommit; CompiledSourceTree=$taskIdentity.SourceTree
            RequestedSourceCommit=$taskCurrent.SourceCommit; RequestedSourceTree=$taskCurrent.SourceTree
            SourceDigest=$taskCurrent.SourceDigest; SdkVersion=$SdkVersion; TargetFramework=$TargetFramework; Configuration=$Configuration
            CompilationInputsVerified=$true; ArtifactsVerified=$true; ArtifactDigest=$taskArtifacts.Digest; Request=$taskRequest
        }
        Write-Utf8 $Output ($taskExecution | ConvertTo-Json -Depth 8)
    }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    exit 1
}
