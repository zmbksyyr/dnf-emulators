param(
    [string]$VcVars = $env:VCVARS64,
    [string]$OutDir
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $VcVars)) { throw "vcvars64.bat not found: $VcVars" }
$root = $PSScriptRoot
if (-not $OutDir) { $OutDir = Join-Path $root 'bin' }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = [IO.Path]::GetFullPath($OutDir)
$buildScript = Join-Path $OutDir 'build-proxy.cmd'
$stdoutLog = Join-Path $OutDir 'build.stdout.log'
$stderrLog = Join-Path $OutDir 'build.stderr.log'
$cmd = @"
@echo off
call "$VcVars" >nul
if errorlevel 1 exit /b 1
cd /d "$root"
cl /nologo /c /O2 /MD /W3 /Fo:"$OutDir\glauncher_proxy.obj" glauncher_proxy.c
if errorlevel 1 exit /b 2
ml64 /nologo /c /Fo"$OutDir\glauncher_proxy_thunks.obj" glauncher_proxy_thunks.asm
if errorlevel 1 exit /b 3
cl /nologo /LD /O2 /MD /Fe:"$OutDir\glauncher_sdk.dll" "$OutDir\glauncher_proxy.obj" "$OutDir\glauncher_proxy_thunks.obj" user32.lib /link /DEF:glauncher_proxy.def /MACHINE:X64 /OUT:"$OutDir\glauncher_sdk.dll" /IMPLIB:"$OutDir\glauncher_sdk.lib"
if errorlevel 1 exit /b 4
"@
Set-Content -LiteralPath $buildScript -Value $cmd -Encoding ASCII
& cmd.exe /c "`"$buildScript`" > `"$stdoutLog`" 2> `"$stderrLog`""
$code = $LASTEXITCODE
if ($code -ne 0) {
    $out = Get-Content -LiteralPath $stdoutLog -ErrorAction SilentlyContinue
    $err = Get-Content -LiteralPath $stderrLog -ErrorAction SilentlyContinue
    throw "proxy DLL build failed ($code):`n$out`n$err"
}
Get-Item -LiteralPath (Join-Path $OutDir 'glauncher_sdk.dll') | Select-Object FullName, Length, LastWriteTime