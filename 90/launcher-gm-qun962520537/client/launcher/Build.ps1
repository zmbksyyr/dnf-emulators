[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'),
    [string]$ArtifactsDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('mo90-launcher-' + [guid]::NewGuid().ToString('N'))),
    [string]$DotNet = 'dotnet',
    [string]$Flutter,
    [string]$CMake,
    [string]$NuGetConfig,
    [string]$ProfilePath,
    [string]$UpdatePackage,
    [Parameter(Mandatory=$true)][string]$GameDirectory,
    [string]$AssistDirectory,
    [switch]$Offline
)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$stage = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$GameDirectory = (Get-Item -LiteralPath $GameDirectory -ErrorAction Stop).FullName
if (!$AssistDirectory) { $AssistDirectory = $GameDirectory }
$AssistDirectory = (Get-Item -LiteralPath $AssistDirectory -ErrorAction Stop).FullName
if (!(Test-Path -LiteralPath (Join-Path $GameDirectory 'DNF.exe') -PathType Leaf) -or
    !(Test-Path -LiteralPath (Join-Path $AssistDirectory 'xkr32/xkr32.exe') -PathType Leaf)) {
    throw 'Supply the matching DNF.exe directory and the directory containing xkr32/xkr32.exe.'
}
$clientComponentRoot = Join-Path $GameDirectory 'app'
$clientLibraries = @('K7P4.dll','V2N8.dll','Q6R3.dll')
foreach ($library in $clientLibraries) {
    $inputFile = Join-Path $clientComponentRoot $library
    if (![IO.File]::Exists($inputFile) -or [IO.FileInfo]::new($inputFile).Length -eq 0) {
        throw "配套客户端缺少 app/$library，请使用发行方提供的完整客户端作为 -GameDirectory。"
    }
}
$intermediate = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactsDirectory)
$project = Join-Path $intermediate 'source'
$work = Join-Path $project 'Flutter'
$core = Join-Path $intermediate 'host'
$bootstrap = Join-Path $intermediate 'bootstrap'
$app = Join-Path $stage 'app'
if ($ProfilePath) {
    $text = [IO.File]::ReadAllText((Get-Item -LiteralPath $ProfilePath -ErrorAction Stop).FullName)
    if ($text -match 'PRIVATE KEY|"[^"\s]*(?:password|private|secret|token|credential)[^"\s]*"\s*:') { throw 'Refusing to distribute private configuration.' }
    $public = $text | ConvertFrom-Json
    $origin = $public.ApiUrl -as [uri]
    $gameIp = $public.GameHost -as [ipaddress]
    if (-not $origin -or -not $origin.IsAbsoluteUri -or $origin.Scheme -ne 'https' -or $origin.IsLoopback -or
        $origin.Host -eq '0.0.0.0' -or $origin.UserInfo -or $origin.AbsolutePath -ne '/' -or $origin.Query -or $origin.Fragment -or
        $public.SettingsUrl -cne ($public.ApiUrl.TrimEnd('/') + '/launcher/settings.json') -or
        $public.CertificateSha256 -notmatch '^[0-9a-fA-F]{64}$' -or -not $gameIp -or
        $gameIp.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or [ipaddress]::IsLoopback($gameIp) -or
        $gameIp.ToString() -ne $public.GameHost -or $gameIp.GetAddressBytes()[0] -eq 0 -or $gameIp.GetAddressBytes()[0] -ge 224 -or
        -not $public.UpdatePublicKey -or -not $public.ExeSha256 -or -not $public.PvfSha256) {
        throw 'Supply the player profile with the public HTTPS gateway, certificate SHA-256 and game IPv4.'
    }
    $columns = @('ApiUrl','CertificateSha256','UpdatePublicKey','SettingsUrl','GameHost','BootstrapPort','ExeSha256','PvfSha256',
        'DefaultClientDirectory','ServerProfile','RegistrationUrl','RegistrationCertificateSha256','AllowedCloudDownloadHosts',
        'DownloadTransportPolicy','ChannelHistory','MinimumLauncherVersion','EnableQQBinding','RequireQQBinding','AntiCheat',
        'ChannelServerId','PreviousChannelServerId')
    foreach ($column in $public.PSObject.Properties.Name) { if ($column -notin $columns) { throw 'Unexpected field in public player profile.' } }
}
if (-not $Flutter) { $Flutter = if ($env:FLUTTER_SDK) { Join-Path $env:FLUTTER_SDK 'bin/flutter.bat' } else { 'flutter.bat' } }
if ($Flutter -notin @('flutter','flutter.bat') -and (Test-Path -LiteralPath $Flutter -PathType Container)) {
    $Flutter = Join-Path $Flutter 'bin/flutter.bat'
}
$Flutter = (Get-Command $Flutter -ErrorAction Stop).Source
$DotNet = (Get-Command $DotNet -ErrorAction Stop).Source
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -products '*' -version '[17.0,18.0)' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio 2022 with the Desktop development with C++ workload is required.' }
if (-not $CMake) { $CMake = Join-Path $vs 'Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin/cmake.exe' }
$CMake = (Get-Command $CMake -ErrorAction Stop).Source
$crt = Get-ChildItem -LiteralPath (Join-Path $vs 'VC/Redist/MSVC') -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+' } | Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'x64/Microsoft.VC143.CRT' } |
    Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
if (-not $crt) { throw 'Install the MSVC 143 x64 redistributable components.' }
foreach ($path in @($project, $app)) { [void][IO.Directory]::CreateDirectory($path) }
# Build a clean copy in the artifacts directory. Keep machine-local Flutter state outside the source tree.
foreach ($folder in @('Flutter','Bootstrap')) {
    $base = Join-Path $PSScriptRoot $folder
    foreach ($item in Get-ChildItem -File -Recurse -LiteralPath $base) {
        $relative = $item.FullName.Substring($base.Length + 1)
        if ($relative -match '(^|[\\/])(?:build|ephemeral|\.dart_tool|\.plugin_symlinks)([\\/]|$)' -or $item.Name -like '.flutter-plugins*') { continue }
        $dest = Join-Path (Join-Path $project $folder) $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        Copy-Item -LiteralPath $item.FullName -Destination $dest -Force
    }
}
. (Join-Path $PSScriptRoot 'Sign-Release.ps1')
$publicKey = Join-Path $project 'Bootstrap/mo90.pub'
$signer = New-Mo90SigningContext $publicKey
try {
$publish = @('publish', (Join-Path $PSScriptRoot 'Host/Launcher.Host.csproj'), "-p:Mo90PublicKey=$publicKey", "-p:ClientComponentRoot=$clientComponentRoot", '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'true', '-p:UseSharedCompilation=false', '--artifacts-path', (Join-Path $intermediate 'dotnet'), '--output', $core)
if ($NuGetConfig) { $publish += @('--configfile', (Get-Item -LiteralPath $NuGetConfig).FullName, '-p:NuGetAudit=false') }
& $DotNet @publish
if ($LASTEXITCODE -ne 0) { throw 'Unable to publish the launcher host.' }
Push-Location -LiteralPath $work
try {
    $pub = @('--no-version-check','--suppress-analytics','pub','get')
    if ($Offline) { $pub += '--offline' }
    & $Flutter @pub
    if ($LASTEXITCODE -ne 0) { throw 'Flutter dependency restore failed.' }
    & $Flutter --no-version-check --suppress-analytics build windows --release --no-pub
    if ($LASTEXITCODE -ne 0) { throw 'Flutter Windows build failed.' }
} finally { Pop-Location }
& $CMake -S (Join-Path $project 'Bootstrap') -B $bootstrap -G 'Visual Studio 17 2022' -A x64 "-DCMAKE_GENERATOR_INSTANCE=$vs"
if ($LASTEXITCODE -ne 0) { throw 'Unable to configure the Windows entry point.' }
& $CMake --build $bootstrap --config Release
if ($LASTEXITCODE -ne 0) { throw 'Unable to compile the Windows entry point.' }
foreach ($item in Get-ChildItem -LiteralPath (Join-Path $work 'build/windows/x64/runner/Release')) {
    Copy-Item -LiteralPath $item.FullName -Destination $app -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $core 'DNF90.Core.exe') -Destination $app -Force
foreach ($library in $clientLibraries) {
    Copy-Item -LiteralPath (Join-Path $clientComponentRoot $library) -Destination $app -Force
}
foreach ($name in @('msvcp140.dll','vcruntime140.dll','vcruntime140_1.dll')) {
    Copy-Item -LiteralPath (Join-Path $crt $name) -Destination $app -Force
}
Copy-Item -LiteralPath (Join-Path $bootstrap 'Release/DNF90Launcher.exe') -Destination (Join-Path $stage '墨客登录器.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE.PurpleMagic') -Destination $app -Force
[IO.File]::WriteAllText((Join-Path $app 'build-flavor.json'), '{"format":1,"flavor":"standard","version":"1.2.3","sourceRevision":"open","serverProfile":"s5a3"}', $utf8)
[IO.File]::WriteAllText((Join-Path $stage 'launcher.id'), "DNF90-Flutter-bundle-v1", $utf8)
if ($ProfilePath) { [IO.File]::WriteAllText((Join-Path $stage 'profile.json'), $text, $utf8) }
Write-Mo90Release $signer $publicKey $stage $GameDirectory (Join-Path $stage 'mo90.release.id') $AssistDirectory
} finally { $signer.Dispose() }
if ($UpdatePackage) {
    $package = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($UpdatePackage)
    if ($package.StartsWith($app + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Write the update ZIP outside app/.' }
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($package))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $package, [IO.Compression.CompressionLevel]::Optimal, $false)
}
Write-Output (Join-Path $stage '墨客登录器.exe')
