param(
 [string]$Go=$env:DFO_GO,
 [string]$Compiler=$env:DFO_DLL_CC,
 [string]$OutputDirectory
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
if(-not $Go){$Go=(Get-Command go -ErrorAction Stop).Source}
if(-not $Compiler){$Compiler=(Get-Command x86_64-w64-mingw32-gcc -ErrorAction Stop).Source}
if(-not $OutputDirectory){$OutputDirectory=Join-Path $project 'gm/internal/dllbridge/assets'}
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$oldCGO=$env:CGO_ENABLED
$oldCC=$env:CC
try{
 $env:CGO_ENABLED='1';$env:CC=$Compiler
 & $Go -C (Join-Path $project 'gm') build -trimpath -buildmode=c-shared -ldflags '-s -w' -o (Join-Path $OutputDirectory '115us-difficulty.dll') ./cmd/difficulty-dll
 if($LASTEXITCODE -ne 0){throw '难度执行器DLL构建失败'}
 & $Compiler -shared -O2 -Wall -Wextra -Werror -static -s '-Wl,--no-insert-timestamp' (Join-Path $project 'native/difficulty-loader/loader.c') (Join-Path $project 'native/difficulty-loader/loader.def') -o (Join-Path $OutputDirectory 'dinput8.dll')
 if($LASTEXITCODE -ne 0){throw '自动加载代理DLL构建失败'}
 Get-FileHash (Join-Path $OutputDirectory '*.dll') -Algorithm SHA256
}finally{$env:CGO_ENABLED=$oldCGO;$env:CC=$oldCC}
