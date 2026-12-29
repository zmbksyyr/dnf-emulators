#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Reference,
    [Parameter(Mandatory)][string]$Client,
    [switch]$WelfareOnly,
    [string]$Revision='fe7b0a0654335247c1dbf28d8723b706a12136d7'
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=Split-Path $PSScriptRoot -Parent
$work=Join-Path $root 'Work/MockBattlePvf'
$runtime=Join-Path $work 'Runtime'
$inputDir=Join-Path $work '输入'
$source=Join-Path $Client 'Script.pvf'
$output=Join-Path $Client 'Script.Festival.pvf'
if(Test-Path -LiteralPath $output){throw "请先处理现有候选 $output"}
if(!(Test-Path -LiteralPath (Join-Path $root 'Server/artifacts/bin/Serve100.Host/release/Serve100.Infrastructure.dll'))){throw '需先构建 Release 服务端'}
New-Item -ItemType Directory -Path $runtime,$inputDir -Force | Out-Null
$sdk=Join-Path $work 'CN100.ModRuntime.zip'
git -C $Reference show "${Revision}:构建支持/内嵌资源/CN100.ModRuntime.zip" > $sdk
[IO.Compression.ZipFile]::ExtractToDirectory($sdk,$runtime,$true)
$dir='02-开发源码/100CN启动器/内置修复/'
$groups=@('2347','_variants/2347','_variants/juice-2018','2403','2365','_variants/2365','_variants/joust-lancelot')
if(!$WelfareOnly){$groups+='2532'}
$files=foreach($group in $groups){
    git -C $Reference -c core.quotepath=false ls-tree -r --name-only $Revision -- "$dir$group/"
}
$sequence=0
$targets=foreach($file in $files){
    $parts=($file.Substring($dir.Length) -replace '^_variants/','').Split('/',2)
    $owner=if($parts[0] -eq 'juice-2018'){'2347'}elseif($parts[0] -eq 'joust-lancelot'){'2365'}else{$parts[0]}
    $rel=$parts[1]
    if($owner -in '2403','2365' -and $rel -eq 'merge/list/stackable.lst'){continue}
    if(!$WelfareOnly -and $owner -eq '2365' -and $rel -eq 'merge/list/npc.lst'){continue}
    if($rel -notmatch '^(merge|pvf)/(.+)$'){throw "未识别的修复项 $rel"}
    $target=$Matches[2]
    $merge=$Matches[1] -eq 'merge'
    $i=$sequence++
    $path=Join-Path $inputDir "$i.txt"
    git -C $Reference show "${Revision}:$file" > $path
    # 参考启动器 ActivityRepairSchedule.AllDayAsset03 的日期处理。
    if($owner -in '2347','2365' -and ($target.EndsWith('.stk') -or $target.EndsWith('.evt'))){
        $script=[IO.File]::ReadAllText($path)
        $timestamp='20\d{2}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}'
        if($target.EndsWith('.stk')){
            $script=$script -creplace ('(?m)^[ \t]*\[(?:expiration date|usable datetime|usable period)\][ \t]*\r?\n[ \t]*\u0060'+$timestamp+'\u0060[ \t]*(?:\r?\n|$)'),''
        }else{
            $script=$script.Replace('2018-07-19 06:00:00','2000-01-01 06:00:00').Replace('2018-08-02 06:00:00','2038-01-19 11:14:07')
        }
        [IO.File]::WriteAllText($path,$script)
    }
    $extraLists=if($rel -eq 'merge/list/stackable.lst'){'2403','2365'}
        elseif($rel -eq 'merge/list/npc.lst' -and $owner -eq '2532'){'2557','2365'}
    foreach($extra in $extraLists){
        $rows=git -C $Reference show "${Revision}:02-开发源码/100CN启动器/内置修复/$extra/$rel"
        Add-Content -LiteralPath $path -Value $rows -Encoding utf8NoBOM
    }
    [pscustomobject]@{Owner=$owner;Target=$target;Merge=$merge;Hash=(Get-FileHash -LiteralPath $path).Hash;RepairKey=$owner}
}
$targets | ConvertTo-Json -AsArray | Set-Content -LiteralPath (Join-Path $work '配方.json') -Encoding utf8NoBOM
$project=Join-Path $PSScriptRoot 'MockBattlePvf/MockBattlePvf.csproj'
dotnet run --project $project -c Release -- $work $source $output (Join-Path $root 'Server/Data/Pvf/Client100Profile.json')
