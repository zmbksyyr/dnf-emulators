$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $output=Join-Path ([IO.Path]::GetTempPath()) ('RaidChecksBuild-'+[Guid]::NewGuid())
    dotnet build tools/RaidChecks/RaidChecks.csproj -c Release --artifacts-path $output
    if($LASTEXITCODE){throw 'build failed'}
    dotnet (Join-Path $output 'bin/RaidChecks/release/RaidChecks.dll')
    exit $LASTEXITCODE
} finally { Pop-Location }
