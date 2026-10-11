[CmdletBinding()]
param([string]$Root='')
$ErrorActionPreference='Stop'
if(!$Root){$Root=Split-Path -Parent $PSScriptRoot}
Push-Location -LiteralPath $Root
try {
    & python (Join-Path $Root 'Tool/Check-PublicSource.py') --root $Root
    if($LASTEXITCODE -ne 0){throw 'Public file and Markdown link check failed'}
    & (Join-Path $Root 'Tool/Commands/BUILD.bat')
    if($LASTEXITCODE -ne 0){throw 'Build failed'}
    & dotnet (Join-Path $Root 'Server/Next/artifacts/bin/Serve100.Tests/release/Serve100.Tests.dll') --root (Join-Path $Root 'Server/Next') --suite basic
    exit $LASTEXITCODE
}catch{[Console]::Error.WriteLine($_.Exception.Message);exit 1}finally{Pop-Location}
