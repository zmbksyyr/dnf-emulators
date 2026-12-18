param([string]$Compiler)
$ErrorActionPreference='Stop'
$root=$PSScriptRoot
if(-not $Compiler){
 $base=Split-Path (Get-Command g++ -ErrorAction Stop).Source
 $Compiler=Join-Path $base 'i686-w64-mingw32-g++.exe'
}
if(-not(Test-Path -LiteralPath $Compiler)){throw 'x86 compiler not found'}
$out=Join-Path $root 'build'
New-Item -ItemType Directory -Path $out -Force|Out-Null
# Existing delivery bytes are backed up before rebuilding.
foreach($name in @('ST.dll','policy_tests.exe')){
 $file=Join-Path $out $name
 if(Test-Path -LiteralPath $file){
  $backup=Join-Path $root ('backup\build-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
  New-Item -ItemType Directory -Path $backup -Force|Out-Null
  Copy-Item -LiteralPath $file -Destination (Join-Path $backup $name)
 }
}
& $Compiler -std=c++17 -O2 -Wall -Wextra -Werror -static -static-libgcc -static-libstdc++ (Join-Path $root 'tests\policy_tests.cpp') -o (Join-Path $out 'policy_tests.exe')
if($LASTEXITCODE -ne 0){throw 'policy test build failed'}
& (Join-Path $out 'policy_tests.exe')
if($LASTEXITCODE -ne 0){throw 'policy tests failed'}
& $Compiler -std=c++17 -O2 -Wall -Wextra -Werror -static (Join-Path $root 'tests\version_tests.cpp') -o (Join-Path $out 'version_tests.exe')
if($LASTEXITCODE -ne 0){throw 'version test build failed'}
& (Join-Path $out 'version_tests.exe')
if($LASTEXITCODE -ne 0){throw 'version tests failed'}
& $Compiler -std=c++17 -O2 -Wall -Wextra -Werror -shared -static -static-libgcc -static-libstdc++ -fno-exceptions -fno-rtti (Join-Path $root 'src\st.cpp') -o (Join-Path $out 'ST.dll') -lbcrypt -luser32 '-Wl,--no-insert-timestamp'
if($LASTEXITCODE -ne 0){throw 'DLL build failed'}
Get-FileHash -LiteralPath (Join-Path $out 'ST.dll') -Algorithm SHA256

& $Compiler -std=c++17 -O2 -Wall -Wextra -Werror -static -municode (Join-Path $root 'tests\reject_host.cpp') -o (Join-Path $out 'reject_host.exe')
if($LASTEXITCODE -ne 0){throw 'reject host build failed'}
& (Join-Path $out 'reject_host.exe') (Join-Path $out 'ST.dll')
if($LASTEXITCODE -ne 0){throw 'wrong-version loader test failed'}
python (Join-Path $root 'tests\verify_pe.py')
if($LASTEXITCODE -ne 0){throw 'PE verification failed'}
