#Requires -Version 7.2
param(
    [Parameter(Mandatory)][string]$Config,
    [Parameter(Mandatory)][ValidateSet('Routes', 'Cache', 'Careers', 'Maps', 'Pools')][string]$Case
)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Config
$settings = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
if (!$settings.pvf.path -or $settings.catalog -or $settings.debug_mixed) {
    throw '请提供原生资源配置'
}
$archive = [IO.Path]::GetFullPath($settings.pvf.path, $file.DirectoryName)
if (!(Test-Path -LiteralPath $archive -PathType Leaf)) { throw '未找到配置中的资源文件' }
$prior = @{}
foreach ($key in 'S9A5_PVF_INPUT','S9A5_PVF_ACCEPTANCE_CONFIG','DNF_RESOURCE_PROFILE','DNF_RESOURCE_TRACE','DNF_RESOURCE_CACHE','DNF_RESOURCE_REBUILD') {
    $prior[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try {
    $env:DNF_RESOURCE_PROFILE = 'full'
    $env:DNF_RESOURCE_TRACE = $null
    $env:DNF_RESOURCE_CACHE = $null
    $env:DNF_RESOURCE_REBUILD = $null
    $env:S9A5_PVF_INPUT = $archive
    $env:S9A5_PVF_ACCEPTANCE_CONFIG = $file.FullName
    $package = if ($Case -in 'Maps','Pools') { 's9-resources' } else { 's9-application' }
    $test = switch ($Case) {
        'Routes' { 'tests::dungeons::catalog::v50_discovers_original_routes_without_selector_configuration' }
        'Careers' { 'tests::characters::pvf_careers_create_and_enter_through_the_protocol' }
        'Maps' { 'dungeons::pvf::skycastle::tests::v50_map_scripts_reuse_and_eviction' }
        'Pools' { 'dungeons::loot::tests::v50_shared_layouts_and_drop_pools' }
        'Cache' { 'bootstrap::resource_cache::equivalence::v50_cold_and_hot_catalogs_agree' }
    }
    if ($Case -eq 'Cache') {
        $env:DNF_RESOURCE_TRACE = '1'
        $env:DNF_RESOURCE_CACHE = Join-Path ([IO.Path]::GetTempPath()) ('resource-test-' + [guid]::NewGuid().ToString('N'))
        Write-Output "本轮静态缓存 $env:DNF_RESOURCE_CACHE"
    }
    $output = cargo test -p $package --lib --locked $test -- --exact --ignored --nocapture 2>&1
    $code = $LASTEXITCODE
    $output | Write-Output
    if ($code -or !($output -match 'test result: ok\. 1 passed')) { throw '未完成指定的资源用例' }
    if ($Case -eq 'Cache' -and (!($output -match 'resource index_hit') -or !($output -match 'resource catalog_hit') -or !($output -match 'resource cache_hit'))) {
        throw '未观察到全部缓存命中标志'
    }
} finally {
    Pop-Location
    foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key, $prior[$key]) }
}
