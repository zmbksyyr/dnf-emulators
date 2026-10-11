[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$DigestOnly
)

# Dot-source this file to reuse Get-LocalSourceDigest without starting a build.
function ConvertTo-LocalCandidateArgument([string]$Value) {
    $builder = New-Object Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($character in $Value.ToCharArray()) {
        if ($character -eq [char]92) { $slashes++; continue }
        if ($character -eq [char]34) {
            [void]$builder.Append(('\' * (2 * $slashes + 1)))
            [void]$builder.Append('"')
        } else {
            [void]$builder.Append(('\' * $slashes))
            [void]$builder.Append($character)
        }
        $slashes = 0
    }
    [void]$builder.Append(('\' * (2 * $slashes)))
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Invoke-LocalCandidateNative([string]$File, [string[]]$Arguments, [string]$WorkingDirectory) {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $File
    $info.Arguments = (($Arguments | ForEach-Object { ConvertTo-LocalCandidateArgument $_ }) -join ' ')
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
    $info.StandardErrorEncoding = New-Object Text.UTF8Encoding($false)
    $process = [Diagnostics.Process]::Start($info)
    try {
        # Read both pipes concurrently, including Git's UTF-8, NUL-delimited paths.
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            Stdout = $stdout.GetAwaiter().GetResult()
            Stderr = $stderr.GetAwaiter().GetResult()
        }
    } finally { $process.Dispose() }
}

function Invoke-LocalCandidateGit([string]$Repository, [string[]]$Arguments) {
    $git = (Get-Command git -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $result = Invoke-LocalCandidateNative $git (@('-C', $Repository, '-c', 'core.quotepath=false') + $Arguments) $Repository
    if ($result.ExitCode -ne 0) {
        throw ('Git failed (exit=' + $result.ExitCode + '): ' + $result.Stderr.Trim())
    }
    return $result.Stdout
}

function Assert-LocalCandidateNoReparse([string]$Boundary, [string]$Path) {
    $base = [IO.Path]::GetFullPath($Boundary).TrimEnd('\', '/')
    $absolute = [IO.Path]::GetFullPath($Path)
    $prefix = $base + [IO.Path]::DirectorySeparatorChar
    if (![string]::Equals($absolute.TrimEnd('\', '/'), $base, [StringComparison]::OrdinalIgnoreCase) -and
        !$absolute.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Path is outside its permitted directory: ' + $absolute)
    }
    $current = $base
    if (Test-Path -LiteralPath $current) {
        if (((Get-Item -LiteralPath $current -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw ('Reparse points are not supported in the build/deployment path: ' + $current)
        }
    }
    if ($absolute.Length -le $prefix.Length) { return }
    foreach ($part in $absolute.Substring($prefix.Length).Split([char[]]@([char]92, [char]47), [StringSplitOptions]::RemoveEmptyEntries)) {
        $current = Join-Path $current $part
        if (Test-Path -LiteralPath $current) {
            if (((Get-Item -LiteralPath $current -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw ('Reparse points are not supported in the build/deployment path: ' + $current)
            }
        }
    }
}

function Get-LocalCandidateChildPath([string]$Boundary, [string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or [IO.Path]::IsPathRooted($Relative)) {
        throw ('Expected a relative source path: ' + $Relative)
    }
    $parts = $Relative.Replace('\', '/').Split('/')
    if (@($parts | Where-Object { $_ -eq '..' -or $_ -eq '.' -or $_ -eq '' }).Count -ne 0) {
        throw ('Invalid relative source path: ' + $Relative)
    }
    $base = [IO.Path]::GetFullPath($Boundary).TrimEnd('\', '/')
    $absolute = [IO.Path]::GetFullPath((Join-Path $base $Relative))
    if (!$absolute.StartsWith($base + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Source path escaped its permitted directory: ' + $Relative)
    }
    Assert-LocalCandidateNoReparse $base $absolute
    return $absolute
}

function Test-LocalCandidateSourcePath([string]$Relative) {
    $parts = $Relative.Replace('\', '/').Split('/')
    foreach ($part in $parts) {
        if ($part -in @('.git', 'Work', 'runtime', 'artifacts', 'bin', 'obj', 'dist', '.vs', '__pycache__',
                'private-inputs', 'private-client', 'private-launcher', 'private-evidence', 'Handoff', 'client-start', 'LocalTools')) {
            return $false
        }
    }
    $name = $parts[$parts.Length - 1]
    if ($name -eq 'local.json' -or $name -like '*.local.json' -or
        $name -match '\.(db|db3|sqlite|sqlite3)(-.*)?$') { return $false }
    return $true
}

function Get-LocalCandidateFileHash([string]$Path) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($Path)
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
    finally { $stream.Dispose(); $algorithm.Dispose() }
}

function Get-LocalCandidateSourceState([string]$Repository) {
    $repositoryPath = [IO.Path]::GetFullPath($Repository).TrimEnd('\', '/')
    if (![IO.Directory]::Exists($repositoryPath)) { throw ('Repository does not exist: ' + $repositoryPath) }
    Assert-LocalCandidateNoReparse $repositoryPath $repositoryPath
    $gitRoot = (Invoke-LocalCandidateGit $repositoryPath @('rev-parse', '--show-toplevel')).TrimEnd("`r", "`n")
    if (![string]::Equals([IO.Path]::GetFullPath($gitRoot).TrimEnd('\', '/'), $repositoryPath, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The build Root must be the exact Git repository root, not a directory inside another checkout.'
    }
    $commit = (Invoke-LocalCandidateGit $repositoryPath @('rev-parse', '--verify', 'HEAD')).TrimEnd("`r", "`n")
    if ($commit -notmatch '^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$') { throw 'A committed Git HEAD is required for the detached candidate.' }
    $text = Invoke-LocalCandidateGit $repositoryPath @('ls-files', '--cached', '--others', '--exclude-standard', '-z', '--', '.')
    $names = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($name in $text.Split([char[]]@([char]0), [StringSplitOptions]::RemoveEmptyEntries)) {
        $relative = $name.Replace('\', '/')
        if (Test-LocalCandidateSourcePath $relative) { [void]$names.Add($relative) }
    }
    [string[]]$paths = @($names)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $manifest = New-Object Text.StringBuilder
    $records = New-Object 'Collections.Generic.List[object]'
    foreach ($relative in $paths) {
        $path = Get-LocalCandidateChildPath $repositoryPath $relative
        if ([IO.Directory]::Exists($path)) { throw ('Git submodules/directories are not supported as source files: ' + $relative) }
        $exists = [IO.File]::Exists($path)
        $sha = if ($exists) { Get-LocalCandidateFileHash $path } else { '<DELETED>' }
        [void]$manifest.Append($relative).Append([char]0).Append($sha).Append([char]0)
        $records.Add([pscustomobject]@{ Path = $relative; Exists = $exists; SHA256 = $sha })
    }
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($manifest.ToString()))).Replace('-', '') }
    finally { $algorithm.Dispose() }
    return [pscustomobject]@{ Root = $repositoryPath; SourceCommit = $commit; SourceDigest = $digest; Files = @($records.ToArray()) }
}

function Get-LocalSourceDigest {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Root)
    $ErrorActionPreference = 'Stop'
    return (Get-LocalCandidateSourceState $Root).SourceDigest
}

function Assert-LocalCandidateSourceFrozen($Initial) {
    $current = Get-LocalCandidateSourceState $Initial.Root
    if ($current.SourceCommit -ne $Initial.SourceCommit -or $current.SourceDigest -ne $Initial.SourceDigest) {
        throw 'The main checkout source or HEAD changed during the candidate build. Preserve the candidate and rebuild from stable source.'
    }
}

function Assert-LocalCandidateServerStopped([string]$Repository) {
    $next = Get-LocalCandidateChildPath $Repository 'Server/Next'
    $hostDll = Get-LocalCandidateChildPath $next 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
    $hostExe = [IO.Path]::ChangeExtension($hostDll, '.exe')
    # Catch a live Host even when readiness is absent or stale. Match the complete
    # executable/DLL argument path, never a same-named server in another checkout.
    $hostArgument = '(?i)(?:^|[\s"])' + [Regex]::Escape($hostDll) + '(?=$|[\s"])'
    foreach ($row in @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='Serve100.Host.exe'" -ErrorAction Stop)) {
        $nativeMatch = $row.ExecutablePath -and [string]::Equals([IO.Path]::GetFullPath([string]$row.ExecutablePath), $hostExe, [StringComparison]::OrdinalIgnoreCase)
        if ($nativeMatch -or ($row.CommandLine -and [Regex]::IsMatch([string]$row.CommandLine, $hostArgument))) {
            throw ('Stop this repository server before building/deploying: PID=' + $row.ProcessId + '; executable=' + $row.ExecutablePath + '; started=' + $row.CreationDate)
        }
    }
    $ready = Get-LocalCandidateChildPath $next 'runtime/next-ready.json'
    if (![IO.File]::Exists($ready)) { return }
    try { $metadata = [IO.File]::ReadAllText($ready) | ConvertFrom-Json } catch { return }
    if (!$metadata.HostPath -or ![string]::Equals([IO.Path]::GetFullPath([string]$metadata.HostPath), $hostDll, [StringComparison]::OrdinalIgnoreCase)) { return }
    $process = $null
    try {
        $process = [Diagnostics.Process]::GetProcessById([int]$metadata.ProcessId)
        $readyMatches = !$process.HasExited -and $process.StartTime.ToUniversalTime().Ticks -eq [long]$metadata.StartedUtcTicks
    } catch { $readyMatches = $false } finally { if ($process) { $process.Dispose() } }
    if ($readyMatches) { throw ('The matching repository Host is still running: PID=' + $metadata.ProcessId) }
}

if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
if ($MyInvocation.InvocationName -eq '.') { return }
$ErrorActionPreference = 'Stop'
$buildLock = $null
$run = $null
try {
    $initial = Get-LocalCandidateSourceState $Root
    if ($DigestOnly) { [Console]::Out.WriteLine($initial.SourceDigest); exit 0 }
    if ($env:OS -ne 'Windows_NT') { throw 'Local candidate deployment requires Windows PowerShell and the Windows process boundary.' }
    Assert-LocalCandidateServerStopped $initial.Root
    $builds = Get-LocalCandidateChildPath $initial.Root 'Work/LocalBuilds'
    [IO.Directory]::CreateDirectory($builds) | Out-Null
    Assert-LocalCandidateNoReparse $initial.Root $builds
    $lockPath = Get-LocalCandidateChildPath $builds 'build.lock'
    $buildLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $runName = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N')
    $run = Get-LocalCandidateChildPath $builds $runName
    [IO.Directory]::CreateDirectory($run) | Out-Null
    $candidate = Get-LocalCandidateChildPath $run 'source'
    [void](Invoke-LocalCandidateGit $initial.Root @('worktree', 'add', '--detach', $candidate, $initial.SourceCommit))
    Assert-LocalCandidateNoReparse $run $candidate

    # Remove HEAD entries absent from the current index, plus tracked private
    # outputs. This also handles staged removals and renames before overlaying.
    $wanted = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    foreach ($record in $initial.Files) { [void]$wanted.Add($record.Path) }
    $candidateNames = Invoke-LocalCandidateGit $candidate @('ls-files', '--cached', '-z', '--', '.')
    foreach ($relative in $candidateNames.Split([char[]]@([char]0), [StringSplitOptions]::RemoveEmptyEntries)) {
        $relative = $relative.Replace('\', '/')
        $target = Get-LocalCandidateChildPath $candidate $relative
        if (!$wanted.Contains($relative) -or !(Test-LocalCandidateSourcePath $relative)) {
            if ([IO.Directory]::Exists($target)) { throw ('Refusing to recursively remove a candidate tracked directory: ' + $relative) }
            if ([IO.File]::Exists($target)) { [IO.File]::Delete($target) }
        }
    }
    foreach ($record in $initial.Files) {
        $target = Get-LocalCandidateChildPath $candidate $record.Path
        if (!$record.Exists) {
            if ([IO.Directory]::Exists($target)) { throw ('Refusing to recursively remove a deleted source directory: ' + $record.Path) }
            if ([IO.File]::Exists($target)) { [IO.File]::Delete($target) }
            continue
        }
        $source = Get-LocalCandidateChildPath $initial.Root $record.Path
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        Assert-LocalCandidateNoReparse $candidate $target
        [IO.File]::Copy($source, $target, $true)
        if ((Get-LocalCandidateFileHash $target) -ne $record.SHA256) { throw ('Source changed while copying the candidate: ' + $record.Path) }
    }
    Assert-LocalCandidateSourceFrozen $initial
    $buildScript = Get-LocalCandidateChildPath $candidate 'Tool/Build-Source.ps1'
    if (![IO.File]::Exists($buildScript)) { throw 'The current source is missing Tool/Build-Source.ps1.' }
    $shell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    Write-Host ('Building the isolated current source without running tests: ' + $candidate)
    $build = Invoke-LocalCandidateNative $shell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $buildScript, '-Mode', 'CompileRun') $candidate
    [IO.File]::WriteAllText((Get-LocalCandidateChildPath $run 'build.stdout.log'), $build.Stdout, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Get-LocalCandidateChildPath $run 'build.stderr.log'), $build.Stderr, [Text.UTF8Encoding]::new($false))
    if ($build.Stdout) { Write-Host $build.Stdout.TrimEnd("`r", "`n") }
    if ($build.Stderr) { [Console]::Error.Write($build.Stderr) }
    if ($build.ExitCode -ne 0) { throw ('Candidate compilation failed (exit=' + $build.ExitCode + '). The previous installed artifacts were preserved.') }
    Assert-LocalCandidateSourceFrozen $initial
    Assert-LocalCandidateServerStopped $initial.Root

    $candidateArtifacts = Get-LocalCandidateChildPath $candidate 'Server/Next/artifacts'
    $candidateHost = Get-LocalCandidateChildPath $candidateArtifacts 'bin/Serve100.Host/release/Serve100.Host.dll'
    if (![IO.File]::Exists($candidateHost)) { throw 'Candidate compilation did not produce the Release Host DLL.' }
    $hostHash = Get-LocalCandidateFileHash $candidateHost
    $next = Get-LocalCandidateChildPath $initial.Root 'Server/Next'
    $installedArtifacts = Get-LocalCandidateChildPath $next 'artifacts'
    $previousArtifacts = Get-LocalCandidateChildPath $run 'previous-artifacts'
    $failedArtifacts = Get-LocalCandidateChildPath $run 'failed-artifacts'
    $runtime = Get-LocalCandidateChildPath $next 'runtime'
    [IO.Directory]::CreateDirectory($runtime) | Out-Null
    Assert-LocalCandidateNoReparse $next $runtime
    $receiptPath = Get-LocalCandidateChildPath $runtime 'installed-source.json'
    $pendingReceipt = Get-LocalCandidateChildPath $runtime ('.installed-source-' + $runName + '.tmp')
    $previousReceipt = Get-LocalCandidateChildPath $run 'previous-installed-source.json'
    $failedReceipt = Get-LocalCandidateChildPath $run 'failed-installed-source.json'
    $receiptJson = ([ordered]@{ Schema = 1; SourceDigest = $initial.SourceDigest; SourceCommit = $initial.SourceCommit; HostSHA256 = $hostHash } | ConvertTo-Json)
    [IO.File]::WriteAllText($pendingReceipt, $receiptJson, [Text.UTF8Encoding]::new($false))
    $oldArtifactsMoved = $false
    $newArtifactsMoved = $false
    $receiptCommitted = $false
    $hadReceipt = [IO.File]::Exists($receiptPath)
    try {
        if ([IO.Directory]::Exists($installedArtifacts)) {
            [IO.Directory]::Move($installedArtifacts, $previousArtifacts)
            $oldArtifactsMoved = $true
        }
        [IO.Directory]::Move($candidateArtifacts, $installedArtifacts)
        $newArtifactsMoved = $true
        $installedHost = Get-LocalCandidateChildPath $installedArtifacts 'bin/Serve100.Host/release/Serve100.Host.dll'
        if ((Get-LocalCandidateFileHash $installedHost) -ne $hostHash) { throw 'Installed Host hash does not match the validated candidate.' }
        Assert-LocalCandidateSourceFrozen $initial
        Assert-LocalCandidateServerStopped $initial.Root
        if ($hadReceipt) { [IO.File]::Replace($pendingReceipt, $receiptPath, $previousReceipt, $true) }
        else { [IO.File]::Move($pendingReceipt, $receiptPath) }
        $receiptCommitted = $true
        [Console]::Out.WriteLine($receiptJson)
    } catch {
        $deploymentFailure = $_.Exception.Message
        try {
            if ($receiptCommitted) {
                if ($hadReceipt) { [IO.File]::Replace($previousReceipt, $receiptPath, $failedReceipt, $true) }
                else { [IO.File]::Move($receiptPath, $failedReceipt) }
            }
            if ($newArtifactsMoved) {
                Assert-LocalCandidateNoReparse $next $installedArtifacts
                Assert-LocalCandidateNoReparse $run $failedArtifacts
                [IO.Directory]::Move($installedArtifacts, $failedArtifacts)
            }
            if ($oldArtifactsMoved) {
                Assert-LocalCandidateNoReparse $run $previousArtifacts
                Assert-LocalCandidateNoReparse $next $installedArtifacts
                [IO.Directory]::Move($previousArtifacts, $installedArtifacts)
            }
        } catch {
            throw ('Deployment failed: ' + $deploymentFailure + '; rollback also failed: ' + $_.Exception.Message + '; preserve ' + $run)
        }
        throw ('Deployment failed and the previous installation was restored: ' + $deploymentFailure + '; candidate retained at ' + $run)
    } finally {
        if ([IO.File]::Exists($pendingReceipt)) {
            Assert-LocalCandidateNoReparse $runtime $pendingReceipt
            [IO.File]::Delete($pendingReceipt)
        }
    }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    if ($run) { [Console]::Error.WriteLine('Candidate and diagnostics retained: ' + $run) }
    exit 1
} finally {
    if ($buildLock) { $buildLock.Dispose() }
}
