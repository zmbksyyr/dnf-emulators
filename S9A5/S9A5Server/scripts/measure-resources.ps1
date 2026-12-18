#Requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$Program,
    [Parameter(Mandatory)][string]$Config,
    [ValidateNotNullOrEmpty()][string]$CacheDirectory
)
$ErrorActionPreference = 'Stop'
$start = [Diagnostics.ProcessStartInfo]::new((Get-Item -LiteralPath $Program).FullName)
$start.UseShellExecute = $false
$start.RedirectStandardError = $true
$start.StandardErrorEncoding = [Text.Encoding]::UTF8
$start.ArgumentList.Add('check')
$start.ArgumentList.Add((Get-Item -LiteralPath $Config).FullName)
$start.Environment.Remove('DNF_RESOURCE_REBUILD') | Out-Null
if ($PSBoundParameters.ContainsKey('CacheDirectory')) {
    $start.Environment['DNF_RESOURCE_CACHE'] = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($CacheDirectory)
} else {
    $start.Environment.Remove('DNF_RESOURCE_CACHE') | Out-Null
}
$start.Environment['DNF_RESOURCE_PROFILE'] = 'full'
$start.Environment['DNF_RESOURCE_TRACE'] = '1'
$clock = [Diagnostics.Stopwatch]::StartNew()
$process = [Diagnostics.Process]::Start($start)
try {
    $native = $false
    $flags = @()
    $totalUs = 0L
    $stage = $null
    while ($null -ne ($line = $process.StandardError.ReadLine())) {
        if ($line -eq 'resource mode=pvf') { $native = $true }
        if ($line.StartsWith('跳过')) {
            Write-Verbose $line
            continue
        }
        if ($line -notmatch '^resource (\w+) (\d+)$') {
            [Console]::Error.WriteLine($line)
            continue
        }
        $stage = $Matches[1]
        $durationUs = [long]$Matches[2]
        if ($stage.EndsWith('_hit') -or $stage -eq 'tutorial_disabled') {
            $flags += $stage
            [Console]::Error.WriteLine($line)
            continue
        }
        $totalUs += $durationUs
        $row = [pscustomobject]@{
            Stage = $stage
            Seconds = [Math]::Round($durationUs / 1e6, 4)
            CumulativeSeconds = [Math]::Round($totalUs / 1e6, 4)
            Elapsed = [Math]::Round($clock.Elapsed.TotalSeconds, 4)
            PrivateMiB = $null
            PeakPrivateMiB = $null
            WorkingSetMiB = $null
            PeakWorkingSetMiB = $null
            Flags = $flags -join ','
        }
        # A very fast check can exit before the final memory sample. Keep the stage time.
        $process.Refresh()
        if (!$process.HasExited) {
            try {
                $row.PrivateMiB = [Math]::Round($process.PrivateMemorySize64 / 1MB, 1)
                if ($IsWindows) {
                    $row.PeakPrivateMiB = [Math]::Round($process.PeakPagedMemorySize64 / 1MB, 1)
                }
                $row.WorkingSetMiB = [Math]::Round($process.WorkingSet64 / 1MB, 1)
                $row.PeakWorkingSetMiB = [Math]::Round($process.PeakWorkingSet64 / 1MB, 1)
            } catch {
                if (!$process.HasExited) { throw }
            }
        }
        $row
    }
    $process.WaitForExit()
    if ($process.ExitCode -ne 0 -or !$native -or $stage -ne 'database') { throw '未完成原生 PVF 资源检查' }
} finally {
    $process.Dispose()
}
