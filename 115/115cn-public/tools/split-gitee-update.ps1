#Requires -Version 7.2
# 接受已签名的 v2（格式 2）和协作者免签名的（格式 3）自动更新包。
# 离线分卷，不上传、不重签、不改原包。格式 3 只校验大小和 SHA-256，用不到签名键。
using namespace System.IO
using namespace System.Security.Cryptography
using namespace System.Text

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Feed,
    [Parameter(Mandatory)][string]$Output,
    [string]$VerifyKey
)
$ErrorActionPreference = 'Stop'
$dir = (Resolve-Path -LiteralPath $Feed).ProviderPath
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if (Test-Path -LiteralPath $dest) { throw '请指定尚不存在的输出目录。' }
$manifest = Get-Item -LiteralPath (Join-Path $dir 'latest.json')
if ($manifest.Length -gt 4096) { throw '清单过大。' }
$json = [File]::ReadAllBytes($manifest.FullName)
$r = [Encoding]::UTF8.GetString($json) | ConvertFrom-Json
$v = $r.Version
if ($r.Format -notin 2,3 -or $v -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or ([version]$v).ToString(3) -cne $v -or
    $r.Size -le 0 -or $r.Size -gt 128MB -or $r.Sha256 -cnotmatch '^[0-9A-F]{64}$') { throw '无效的 v2 更新清单。' }
if ($r.Format -eq 2) {
    if (!$VerifyKey) { throw '格式 2 清单需要 -VerifyKey。' }
    $data = [Encoding]::UTF8.GetBytes("DNF115-console-update-v2`n$v`n$($r.Size)`n$($r.Sha256)`n")
    $key = [ECDsa]::Create()
    try {
        $key.ImportSubjectPublicKeyInfo([File]::ReadAllBytes((Resolve-Path -LiteralPath $VerifyKey).ProviderPath), [ref]$null)
        if (!$key.VerifyData($data, [Convert]::FromBase64String($r.Signature), [HashAlgorithmName]::SHA256,
                [DSASignatureFormat]::IeeeP1363FixedFieldConcatenation)) { throw '清单验签失败。' }
    } finally { $key.Dispose() }
}

$name = "DNF115-$v.zip"
$source = [File]::OpenRead((Join-Path $dir $name))
$joined = [IncrementalHash]::CreateHash([HashAlgorithmName]::SHA256)
try {
    if ($source.Length -ne $r.Size -or [Convert]::ToHexString([SHA256]::HashData($source)) -cne $r.Sha256) {
        throw '更新包与签名清单不一致。'
    }
    $source.Position = 0
    $parts = Join-Path $dest 'gitee'
    [Directory]::CreateDirectory($parts) | Out-Null
    $buffer = [byte[]]::new(1MB)
    $index = 0
    while ($source.Position -lt $source.Length) {
        $index++
        $file = Join-Path $parts ('{0}.{1:D3}' -f $name, $index)
        $length = [Math]::Min([long]64MB, $source.Length - $source.Position)
        $part = [File]::Open($file, [FileMode]::CreateNew)
        try {
            while ($part.Length -lt $length) {
                $n = $source.Read($buffer, 0, [Math]::Min($buffer.Length, [int]($length - $part.Length)))
                if (!$n) { throw '更新包提前结束。' }
                $part.Write($buffer, 0, $n)
            }
        } finally { $part.Dispose() }
        $read = [File]::OpenRead($file)
        try {
            if ($read.Length -ne $length) { throw '分卷长度不符。' }
            while (($n = $read.Read($buffer, 0, $buffer.Length)) -gt 0) { $joined.AppendData($buffer, 0, $n) }
        } finally { $read.Dispose() }
        Write-Output "$([Path]::GetFileName($file)) $length"
    }
    if ([Convert]::ToHexString($joined.GetHashAndReset()) -cne $r.Sha256) { throw '分卷回读校验失败。' }
    [File]::WriteAllBytes((Join-Path $dest 'latest.json'), $json)
    $label = if ($r.Format -eq 2) { 'verified signature' } else { 'unsigned format 3' }
    Write-Output "v$($r.Format) $v : $label, $index part(s), $($r.Size) bytes, SHA256 OK"
} finally {
    $source.Dispose()
    $joined.Dispose()
}
