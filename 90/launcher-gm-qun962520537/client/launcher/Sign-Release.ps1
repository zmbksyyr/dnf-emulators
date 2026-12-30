# Requires PowerShell 7. Use a fresh, in-memory signing key for a complete paired release.
function New-Mo90SigningContext([string]$PublicPath) {
    $curve = [System.Security.Cryptography.ECCurve+NamedCurves]::nistP256
    $signer = [System.Security.Cryptography.ECDsa]::Create($curve)
    if ($null -eq $signer -or $signer.KeySize -ne 256) { throw 'P-256 signing provider unavailable.' }
    $point = $signer.ExportParameters($false).Q
    $banner = "mo90/v2/0/118/11" + [char]10 + '墨客开源，切勿倒卖，交流群号：962520537'
    $mark = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($banner))
    [IO.File]::WriteAllBytes($PublicPath,[byte[]]($point.X + $point.Y + $mark))
    return $signer
}
function Write-Mo90Release($Signer, [string]$PublicPath, [string]$Root, [string]$GameDirectory, [string]$EditionPath, [string]$AssistDirectory = $GameDirectory, [string]$PairedEditionPath = "") {
    $bytes = [IO.MemoryStream]::new()
    try {
        $bytes.Write([IO.File]::ReadAllBytes($PublicPath),64,32)
        # Only a client-only rebuild for an already paired server supplies this path.
        # Fresh releases keep a new random edition. Both routes sign the full manifest.
        if ($PairedEditionPath) {
            $idText = [IO.File]::ReadAllText($PairedEditionPath).Trim()
            if ($idText -cnotmatch '^[a-f0-9]{64}$' -or $idText -eq ('0' * 64)) { throw 'Invalid paired edition.' }
            $edition = [Convert]::FromHexString($idText)
        } else {
            $edition = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
        }
        $bytes.Write($edition,0,32)
        foreach($file in @('墨客登录器.exe','app/DNF90.exe','app/DNF90.Core.exe','app/data/app.so',
                  'app/K7P4.dll','app/V2N8.dll','app/Q6R3.dll','DNF.exe','xkr32/xkr32.exe',
                  'xkr32/xkr32.dll','xkr32/xkr32.deps.json','xkr32/xkr32.runtimeconfig.json')) {
            $dir = if ($file -eq 'DNF.exe') { $GameDirectory } elseif ($file.StartsWith('xkr32/', [StringComparison]::Ordinal)) { $AssistDirectory } else { $Root }
            $path = Join-Path $dir $file
            if([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint){throw "Linked file $file"}
            $stream = [IO.File]::OpenRead($path)
            try {
                if (!$stream.Length) { throw "Empty file $file" }
                $bytes.Write([Security.Cryptography.SHA256]::HashData($stream),0,32)
            } finally { $stream.Dispose() }
        }
        if ($bytes.Length -ne 448) { throw 'Invalid release field count' }
        $sig = $Signer.SignData($bytes.ToArray(),[Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)
        $bytes.Write($sig,0,64)
        [IO.File]::WriteAllBytes((Join-Path $Root 'app/mo90.release'),$bytes.ToArray())
        [IO.File]::WriteAllText($EditionPath,[Convert]::ToHexString($edition).ToLowerInvariant(),[Text.UTF8Encoding]::new($false))
    } finally { $bytes.Dispose() }
}
