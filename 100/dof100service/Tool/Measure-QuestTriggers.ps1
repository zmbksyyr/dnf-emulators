#requires -Version 7.5
<#
.SYNOPSIS
逐条核对 PVF 任务和本次程序集生成的迷宫、地图及电影绑定。只读资源，不访问角色库。
.EXAMPLE
pwsh -NoProfile -File Tool/Measure-QuestTriggers.ps1 -Bin Server/artifacts/bin/Serve100.Tests/release -Output Work/storytrigger-1228
.EXAMPLE
pwsh -NoProfile -File Tool/Measure-QuestTriggers.ps1 -Bin Server/artifacts/bin/Serve100.Tests/release -Baseline Work/before -Output Work/after
.NOTES
每次比较不同构建时用新的 pwsh 进程。quests.csv 按任务索引，rooms.csv 按副本、迷宫、坐标和地图分层。
issues.csv 仅列静态证据缺口，groups.csv 按机制汇总。缺失父任务的 sub 仍在 quests.csv，
其缺父任务和路线信息另列 orphan-subquests.csv。单独的任务分支、运行时专用结算仍需协议复测。
#>
param(
    [string]$Server=(Join-Path $PSScriptRoot '../dist/Server'),
    [string]$Bin='',
    [string]$Baseline='',
    [string]$Output=(Join-Path $PSScriptRoot '../Work/quest-triggers')
)
$ErrorActionPreference='Stop'
$Server=(Resolve-Path -LiteralPath $Server).Path
if(!$Bin){$Bin=Join-Path $Server bin}
$Bin=(Resolve-Path -LiteralPath $Bin).Path
$Output=[IO.Directory]::CreateDirectory($Output).FullName
$hashes=[ordered]@{}
foreach($module in 'Protocol','Game','Infrastructure'){
    $file=Join-Path $Bin "Serve100.$module.dll"
    # 以同一份内存数据计算哈希、读取程序集，长时间扫描不占用并行构建的 DLL。
    $stream=[IO.MemoryStream]::new([IO.File]::ReadAllBytes($file))
    try{
        $hashes[$module]=(Get-FileHash -InputStream $stream).Hash
        $stream.Position=0
        [void][Runtime.Loader.AssemblyLoadContext]::Default.LoadFromStream($stream)
    }finally{$stream.Dispose()}
}
$config=Get-Content -Raw -LiteralPath "$Server/config/local.json" | ConvertFrom-Json
[Serve100.Game.ResourcePins]::Strict=$config.Resources.StrictContentPins ?? $true
$budget=1048576
$source="$Server/Data/Pvf/Script.pvf"
$hashes['PVF']=(Get-FileHash -LiteralPath $source).Hash
$pvf=[Serve100.Infrastructure.Resources.PvfResourceProvider]::new($source,"$Server/Data/Pvf/Client100Profile.json")

# 同名区块用 | 分开，避免将不同前置组折叠为同一个组。
function Get-QuestFields([string]$text){
    $fields=@{}
    foreach($m in [regex]::Matches($text,'(?ms)^\[([^/\]\r\n]+)\](.*?)(?=^\[|\z)')){
        $k=$m.Groups[1].Value
        $v=$m.Groups[2].Value.Trim().Trim([char]96) -replace '\s+',' '
        if($k -eq 'name' -and $fields[$k]){continue} # 后续名称可带角色条件，显示首个名称。
        if($fields[$k]){$fields[$k]+=' | '}
        $fields[$k]+=$v
    }
    return $fields
}
function Get-TriggerKind($quest){
    switch([string]$quest.Kind){
        ClearMap {'目标房间清场或剧情退场'}
        ClearCondition {if($quest.Subtype -eq 11 -and $quest.Data[2] -gt 1){'按本局坐标统计清房'}else{'地下城通关'}}
        HuntEnemy {'指定类型敌人或物件'}
        HuntMonster {'怪物击杀'}
        QuestClear {'子任务全部完成'}
        Cinematic {if($quest.TownCinematicTarget){'城镇电影回调'}else{'地下城电影回调'}}
        MeetNpc {'NPC 会面'}
        Seeking {'材料及金币'}
        SeekAndMeetNpc {'材料及 NPC 会面'}
        ReachRange {if($quest.Subtype -eq 0){'NPC 范围'}else{'区域坐标'}}
        UseItemAndMeetNpc {'使用物品并会面'}
        Unsupported {'目录不支持'}
        default {[string]$quest.Kind}
    }
}

# 逐个 BEHAVIOR 读取，不能把前一段的 GROUP 和下一段的 DESTROY 配到一起。
function Get-MovieEvidence([int]$id){
    if($movieCache.ContainsKey($id)){return $movieCache[$id]}
    $path=$moviePaths[[long]$id]
    $movie=if($path){$pvf.ReadText($path,$budget)}else{''}
    $map=[regex]::Match($movie,'(?im)^\[MAP\]\s*(-?\d+)').Groups[1].Value
    $scenes=[regex]::Matches($movie,'(?ims)^\[SCENE\](.*?)^\[/SCENE\]')
    $destroy=for($s=0;$s -lt $scenes.Count;$s++){
        $scene=$scenes[$s].Value
        if(!$scene.Contains('[DESTROY]')){continue}
        foreach($b in [regex]::Matches($scene,'(?ims)^\[BEHAVIOR\](.*?)^\[/BEHAVIOR\]')){
            if($b.Value -notmatch '\[DESTROY\]\s*\[IS SHOW DIE\]\s*([01])'){continue}
            $show=[int]$Matches[1]
            $group=$b.Value.Contains('[GROUP INFO]')
            foreach($actor in [regex]::Matches($b.Value,'\[ACTOR\]\s*\[TYPE\]\s*\[MONSTER( INDEX)?\]\s*\[INDEX\]\s*(\d+)')){
                [pscustomobject]@{Index=[int]$actor.Groups[2].Value;ByCode=$actor.Groups[1].Success;Scene=$s;Show=$show;Group=$group}
            }
        }
    }
    $movieCache[$id]=[pscustomobject]@{Id=$id;Map=$map;Path=$path;Count=$scenes.Count;Destroy=@($destroy)
        Change=$movie.Contains('[CHANGE MAP]')}
    return $movieCache[$id]
}
function Get-MapEvidence([int]$id){
    if($mapCache.ContainsKey($id)){return $mapCache[$id]}
    $path=$mapPaths[[long]$id]
    $map=if($path){$readMap.Invoke($pvf,@($path,$budget))}else{''}
    $rel=[regex]::Match($map,'(?im)^\[basic action\]\s*`([^`]+)`').Groups[1].Value.Replace('\','/')
    $act=''; $actPath='';$missing=$false
    if($rel){
        $actPath=$path.Substring(0,$path.LastIndexOf('/')+1)+$rel
        try{$act=$pvf.ReadText($actPath,$budget)}catch [IO.FileNotFoundException] {$missing=$true}
    }
    $triggers=foreach($t in [regex]::Matches($act,'(?ims)^\[TRIGGER\](.*?)^\[/TRIGGER\]')){
        $t.Groups[1].Value.Trim() -replace '\s+',' '
    }
    $refs=@([regex]::Matches($act,'(?im)^\[CINEMATIC\]\s*(\d+)') | ForEach-Object {[int]$_.Groups[1].Value} | Sort-Object -Unique)
    $movies=@(foreach($mid in $refs){Get-MovieEvidence $mid})
    $opening=0
    if($act -match '^\s*\[TRIGGER\]\s*(?:\[LIMIT\]\s*1\s*)?\[ON START MAP\]\s*(?:\[DO BEHAVIOR\]\s*\[ME\]\s*0|\[DELAY DO BEHAVIOR\]\s*\[ME\]\s*0\s+\d+)\s*\[/TRIGGER\]\s*\[BEHAVIOR\]\s*\[CINEMATIC\]\s*(\d+)\s*\[/BEHAVIOR\]\s*$'){
        $opening=[int]$Matches[1]
    }
    $body=[regex]::Match($map,'(?ims)^\[monster\](.*?)^\[/monster\]').Groups[1].Value
    $rows=[regex]::Matches($body,'(\d+)\s+(?:-?\d+\s+){7}(?:`[^`]+`\s*)+')
    $teams=[regex]::Match($map,'(?ims)^\[monster team\](.*?)^\[/monster team\]').Groups[1].Value.Trim() -split '\s+'
    $boss=@(for($i=0;$i -lt $rows.Count;$i++){if($rows[$i].Value.Contains('[boss]')){$i}})
    $display=@(foreach($i in $boss){if($rows[$i].Value.Contains('[displayhuntdummy]')){$i}})
    $dummy=@(foreach($i in $boss){if($rows[$i].Value.Contains('[dummy]')){$i}})
    $events=foreach($movie in $movies){
        if($movie.Map -ne "$id"){continue}
        foreach($e in $movie.Destroy){
            $shape=if($e.Group){'group'}else{'single'}
            $actor=if($e.ByCode){"code=$($e.Index)"}else{$e.Index}
            "$($movie.Id)/$($e.Scene)/$actor/$($e.Show)/$shape"
        }
    }
    # 仅单一开场电影、唯一敌对展示首领、本图明确隐藏销毁时预期有终场约束。
    $terminal=$null
    if($opening -and $boss.Count -eq 1 -and $display.Count -eq 1 -and $teams[$display[0]] -gt 0 -and $movies[0].Map -eq "$id"){
        foreach($e in $movies[0].Destroy){
            if(!$e.ByCode -and $e.Index -eq $display[0] -and !$e.Show){$terminal=$e.Index}
        }
    }
    $mapCache[$id]=[pscustomobject]@{Path=$path;ActPath=$actPath;Missing=$missing;Triggers=$triggers -join ' | '
        Movies=$movies;Opening=$opening;Display=$display -join ' ';Dummy=$dummy -join ' ';Terminal=$terminal;Events=$events -join ' '
        ActDestroy=$act.Contains('[DESTROY]')
        Codes=($rows | ForEach-Object {$_.Groups[1].Value}) -join ' ';Teams=$teams -join ' '}
    return $mapCache[$id]
}

try {
    $catalog=[Serve100.Infrastructure.Resources.LocalQuestCatalog]::new($pvf)
    [void]$catalog.Prepare()
    $questPaths=$pvf.ReadIndex('quest',$budget).Entries
    $mapPaths=$pvf.ReadIndex('map',$budget).Entries
    $dungeonPaths=$pvf.ReadIndex('dungeon',$budget).Entries
    $moviePaths=$pvf.ReadIndex('cinematic',$budget).Entries
    $readMap=$pvf.GetType().GetMethod('ReadDungeonMapText',[Reflection.BindingFlags]'Instance,NonPublic')
    $mapCache=@{};$movieCache=@{}
    $dng=[Serve100.Infrastructure.Resources.LocalDungeonCatalog]::new($pvf,$catalog,$null,$null,$null,$null)
    $defs=$dng.PreparedDefinitions()
    $movieCheck=[Serve100.Game.LocalDungeonCinematicDestroy].GetMethod('ValidateQuest')
    $byId=@{};$byQuest=@{};$byMap=@{}
    foreach($d in $defs){
        $byId[[int]$d.Id]+=@($d)
        foreach($qid in $d.QuestConnections){$byQuest[[int]$qid]+=@($d)}
        foreach($room in [Serve100.Game.LocalWisdomStory]::CombatRooms($d)){
            foreach($id in [Serve100.Game.LocalDungeonCombatRules]::QuestRoomMaps($d,$room)){
                if($id){$byMap[[int]$id]+=@($d)}
            }
        }
    }
    $issues=[Collections.Generic.List[object]]::new()
    $orphanFindings=[Collections.Generic.List[object]]::new()
    $rooms=[Collections.Generic.List[object]]::new()
    $seen=@{};$successors=@{}
    function Add-Finding($mechanism,$detail,[switch]$ParentDependent){
        $finding=[pscustomobject]@{Mechanism=$mechanism;Quest=$qid;Name=$name;Kind=$kind;Evidence=$detail}
        if($ParentDependent -and $orphan){$orphanFindings.Add($finding)}
        else{$issues.Add($finding)}
    }
    $quests=foreach($qid in ($questPaths.Keys | Sort-Object)){
        $qid=[int]$qid
        $path=$questPaths[[long]$qid]
        $fields=Get-QuestFields ($pvf.ReadText($path,$budget))
        $name=$fields['name']; $q=$catalog.Get($qid)
        $kind=[string]$q.Kind; $type=([string]$fields['type']).Trim('[',']')
        $grade=([string]$fields['grade']).Trim('[',']')
        $pre=$fields['pre required quest']; $parent=$fields['main quest']; $next=$fields['next relation quest']
        # 独立接取要求父任务存在。只分离 QST 和解析结果一致、父号确实缺失的子步。
        # 前置组缺号、关联提示缺号、父任务存在但目录不支持，仍按原规则报告。
        $orphan=$grade -eq 'sub' -and $q.Parent -gt 0 -and "$parent" -eq "$($q.Parent)" -and
            !$questPaths.ContainsKey([long]$q.Parent)
        if(!$q -or $q.UnsupportedReason -or $kind -eq 'Unsupported'){
            $reason=switch -Wildcard ($q.UnsupportedReason){
                'Repeated/daily*' {'重复、每日或未知任务分类'}
                'Event/account*' {'活动、账号、宠物、职业或隐藏资格'}
                default {'目标、条件或格式'}
            }
            Add-Finding "目录未支持 · $reason" $q.UnsupportedReason
        }
        foreach($n in [regex]::Matches([string]$pre,'-?\d+')){
            if([int]$n.Value -gt 0){$successors[[int]$n.Value]+=@($qid)}
        }
        foreach($k in 'main quest','pre required quest','relation quest','next relation quest'){
            foreach($n in [regex]::Matches([string]$fields[$k],'-?\d+')){
                if([int]$n.Value -gt 0 -and !$questPaths.ContainsKey([long]$n.Value)){
                    Add-Finding '引用的任务未入索引' "$k $($n.Value)" -ParentDependent:($k -eq 'main quest')
                }
            }
        }
        $target=0;$movieId=0
        if($type -eq 'clear map'){$target=[int]([regex]::Match([string]$fields['int data'],'^\d+').Value)}
        if($type -eq 'look cinematic'){
            $movieId=[int]([regex]::Match([string]$fields['int data'],'^\d+').Value)
            if(!$moviePaths.ContainsKey([long]$movieId)){Add-Finding '电影索引缺失' $movieId}
            if($q.DungeonCinematicTarget){$target=[int]$q.DungeonCinematicTarget.Map}
        }
        $targetInfo=if($target){Get-MapEvidence $target}
        $dest=@($q.DestinationDungeons | Where-Object {$_ -gt 0})
        if($kind -eq 'ClearCondition' -and $q.Data[0] -gt 0){$dest+=$q.Data[0]}
        if($kind -in 'HuntEnemy','HuntMonster'){
            $stride=if($kind -eq 'HuntEnemy'){5}else{4}
            for($i=0;$i -lt $q.Data.Length;$i+=$stride){if($q.Data[$i] -gt 0){$dest+=$q.Data[$i]}}
        }
        $dest=@($dest | Sort-Object -Unique)
        $candidates=if($target){$byMap[$target]}else{
            $byQuest[$qid]
            if($q.Parent){$byQuest[[int]$q.Parent]}
            foreach($child in $q.Children){$byQuest[[int]$child]}
            foreach($did in $dest){$byId[[int]$did]}
        }
        $routes=@{}
        foreach($d in $candidates){
            if(!$d -or ($dest.Count -and $d.Id -notin $dest)){continue}
            if(!$d.QuestConnections.IsEmpty -and !$d.QuestConnections.Contains($qid) -and !$d.QuestConnections.Contains([ushort]$q.Parent) -and
                !($q.Children | Where-Object {$d.QuestConnections.Contains($_)})){continue}
            $key="$($d.Id)/$($d.MazeIndex)"
            $routes[$key]=$d
            if($seen[$key]){continue}
            $seen[$key]=$true
            foreach($base in $d.Rooms){
                foreach($scene in $base,$base.CinematicPrelude,$base.CinematicLayer){
                    if(!$scene){continue}
                    $layer=if($scene -eq $base){'base'}elseif($scene -eq $base.CinematicLayer){'layer'}else{'prelude'}
                    $m=Get-MapEvidence $scene.MapId
                    $cast=for($i=0;$i -lt $scene.Monsters.Length;$i++){
                        $actor=$scene.Monsters[$i]
                        "$i/$($actor.Code)/$($actor.Type)/$([int]$actor.Dummy)/$([int]$actor.BlocksRoom)"
                    }
                    $friends=for($i=0;$i -lt $scene.Monsters.Length;$i++){if($scene.Monsters[$i].StoryFriend){$i}}
                    $rules=foreach($rule in $scene.CinematicDestroys){"$($rule.Movie)/$($rule.Index)"}
                    $rooms.Add([pscustomobject]@{
                        Route=$key;QuestConnections=($d.QuestConnections | Sort-Object) -join ' ';Dgn=$dungeonPaths[[long]$d.Id]
                        Start=$d.Start.MapId;Difficulty=$d.Difficulty;SeparateCombatLayer=[Serve100.Game.LocalWisdomStory]::CombatLayer($d,$base)
                        X=$scene.X;Y=$scene.Y;Boss=$d.IsBossRoom($base);Base=$base.MapId;Layer=$layer;Map=$scene.MapId
                        Aliases=($scene.MapAliases | Sort-Object) -join ' ';MapPath=$m.Path;ActorCodes=$m.Codes;Teams=$m.Teams
                        PassiveObjects=$scene.PassiveObjectCodes -join ' ';Npcs=($scene.NpcTemplates | Sort-Object) -join ' '
                        Companions=($scene.Companions | ForEach-Object {$_.Code}) -join ' '
                        RuntimeActors=$cast -join ' ';Act=$m.ActPath;Trigger=$m.Triggers;Opening=$m.Opening
                        Movie=($m.Movies | ForEach-Object {"$($_.Id)/$($_.Map)/$($_.Count)"}) -join ' '
                        Cmt=($m.Movies.Path) -join ' ';ChangeMap=($m.Movies | Where-Object Change).Id -join ' '
                        ActDestroy=$m.ActDestroy;Destroy=$m.Events;DummyBoss=$m.Dummy;DisplayBoss=$m.Display
                        ExpectedTerminal=$m.Terminal;BoundMovieSlots=$rules -join ' '
                        SourceDeaths=$base.TransitionDeaths -join ' ';SharedDestination=$scene.SharedDestination
                        PresentationOnly=$scene.PresentationOnly
                        MovieTerminal=$scene.MovieTerminal;IndependentStage=$scene.IndependentStage;StoryFriends=$friends -join ' '
                    })
                }
            }
        }
        if($target -and !$routes.Count){Add-Finding '目标地图未匹配迷宫' $target -ParentDependent}
        if($target -and !$targetInfo.Path){Add-Finding '目标地图索引缺失' $target}
        $missingDest=@($dest | Where-Object {$_ -notin $routes.Values.Id})
        if(!$target -and $missingDest.Count){
            if(!$routes.Count){Add-Finding '普通目录未匹配目的副本' ($missingDest -join ' ') -ParentDependent}
            else{Add-Finding '多个目的副本仅部分命中普通目录' ($missingDest -join ' ') -ParentDependent}
        }
        # 按实际事件分类逐行列出现有生成点，不把同编号的怪物、敌方 APC 和物件混在一起。
        $hunt=if($kind -in 'HuntEnemy','HuntMonster'){
            for($i=0;$i -lt $q.Data.Length;$i+=$stride){
                $did=$q.Data[$i];$code=$q.Data[$i+2];$category=if($stride -eq 5){$q.Data[$i+3]}else{1}
                if($code -le 0){"$code (按击杀类型判断)";continue}
                $hits=foreach($key in $routes.Keys | Sort-Object){
                    $d=$routes[$key]
                    if($did -gt 0 -and $d.Id -ne $did){continue}
                    foreach($room in [Serve100.Game.LocalWisdomStory]::CombatRooms($d)){
                        if($category -eq 3){
                            if($room.PassiveObjectCodes.Contains($code)){"$key/$($room.MapId)"}
                        }else{
                            foreach($actor in $room.Monsters){
                                if($actor.Code -eq $code -and ($category -eq 2) -eq ($null -ne $actor.AiScriptIndex)){
                                    "$key/$($room.MapId)";break
                                }
                            }
                        }
                    }
                }
                if(!$hits -and $routes.Count -and $did -notin $missingDest){Add-Finding '猎杀目标未见静态生成点' "dungeon=$did code=$code kind=$category"}
                "$code/$category="+($hits -join ',')
            }
        }
        $bindings=foreach($key in $routes.Keys | Sort-Object){
            $d=$routes[$key]
            if(!$target){continue}
            foreach($base in $d.Rooms){
                foreach($scene in $base,$base.CinematicLayer){
                    if(!$scene -or ($scene.MapId -ne $target -and !$scene.MapAliases.Contains($target))){continue}
                    $m=Get-MapEvidence $target
                    $ref="$key/$target"
                    if($m.Missing){Add-Finding '目标动作文件缺失' $m.ActPath}
                    foreach($movie in $m.Movies){if(!$movie.Path){Add-Finding '电影索引缺失' "$ref movie=$($movie.Id)"}}
                    if($movieId -and $movieId -notin $m.Movies.Id){Add-Finding '目标电影未被本图动作直接引用' "$ref movie=$movieId"}
                    if($base -ne $scene -and !$scene.Monsters.Length -and $m.Codes){
                        Add-Finding '分层地图有演员但服务端投影为空' $ref
                    }
                    if(!$d.IsBossRoom($base) -or $null -eq $m.Terminal){continue}
                    $slot=$m.Terminal
                    $rule=[Serve100.Game.LocalDungeonCinematicDestroy]::Rule($scene,$slot)
                    $blocked=$scene.Monsters.Length -gt $slot -and $scene.Monsters[$slot].BlocksRoom
                    $bound=$rule.Movie -eq $m.Opening -and $null -eq $rule.TriggerIndex
                    # 直接执行被测 DLL 的静态资源校验。旧版接口只有副本参数，更新后还要求地图。
                    $eligible=$true
                    try{
                        if($movieCheck.GetParameters().Length -eq 4){
                            [Serve100.Game.LocalDungeonCinematicDestroy]::ValidateQuest($q,$q.Id,$q.Hash,$d.Id)
                        }else{
                            [Serve100.Game.LocalDungeonCinematicDestroy]::ValidateQuest($q,$q.Id,$q.Hash,$d.Id,$scene.MapId)
                        }
                    }catch [IO.InvalidDataException] {$eligible=$false}
                    if(!$bound){Add-Finding '开场电影展示首领无直接退场绑定' "$ref movie=$($m.Opening) slot=$slot"}
                    elseif(!$blocked){Add-Finding '电影展示首领未阻塞清场' "$ref movie=$($m.Opening) slot=$slot"}
                    if(!$eligible){Add-Finding '过场目标未命中副本或地图授权' $ref}
                    "$ref movie=$($m.Opening) slot=$slot bound=$bound blocks=$blocked eligible=$eligible terminal=$($scene.MovieTerminal)"
                }
            }
        }
        [pscustomobject]@{
            Quest=$qid;Name=$name;Grade=$grade;Level=$fields['level'];Qst=$path;OrphanSubquest=$orphan
            Type=$type;Subtype=$fields['sub type'];RawData=$fields['int data'];Npc=$fields['npc index'];CompleteNpc=$fields['complete npc index']
            Parent=$parent;Children=$q.Children -join ' ';Prerequisites=$pre;Answers=$fields['pre required quest answer']
            Job=$fields['job'];Grow=$fields['grow type'];Collisions=$fields['collision quest'];AutoAccept=$fields['auto accept']
            NpcGuide=$fields['go guide'];AreaGuide=$fields['go area guide'];NpcRange=if($q.NpcRangeTarget){
                $r=$q.NpcRangeTarget;"$($r.NpcId)/$($r.Town)/$($r.Area)/$($r.X)/$($r.Y)"
            };TownMovie=if($q.TownCinematicTarget){
                $r=$q.TownCinematicTarget;"$($r.Movie)/$($r.Town)/$($r.Area)"
            }
            Relation=$fields['relation quest'];NextRelation=$next;RequiredBy='';StorySuccessor=$q.StorySuccessor
            Kind=$kind;Data=$q.Data -join ' ';Trigger=Get-TriggerKind $q;HuntMaps=$hunt -join ' | ';UnsupportedReason=$q.UnsupportedReason
            DungeonInfo=$fields['dungeon info'];Destinations=$dest -join ' ';Unmatched=$missingDest -join ' ';Routes=($routes.Keys | Sort-Object) -join ' '
            TargetMap=$target;TargetPath=$targetInfo.Path;TargetAct=$targetInfo.ActPath;Opening=$targetInfo.Opening
            TargetMovie=$movieId;TargetCmt=$moviePaths[[long]$movieId];Terminal=$bindings -join ' | '
        }
    }
    foreach($row in $quests){$row.RequiredBy=($successors[$row.Quest] | Sort-Object -Unique) -join ' '}
    $groups=foreach($g in $issues | Group-Object Mechanism | Sort-Object Name){
        $ids=@($g.Group.Quest | Sort-Object -Unique)
        [pscustomobject]@{Mechanism=$g.Name;Quests=$ids.Count;Findings=$g.Count;Ids=$ids -join ' '}
    }
    if($Baseline){
        # 逐格核对。层数增加时也可能丢失已有剧情入口。
        $old=Import-Csv -LiteralPath (Join-Path $Baseline 'rooms.csv') -Encoding utf8
        function Get-StoryCellKey($row) {
            $row.Route,$row.QuestConnections,$row.X,$row.Y,$row.Base,$row.Layer,$row.Map -join '|'
        }
        $oldKeys=@{}; $newKeys=@{}
        foreach($row in $old){$oldKeys[(Get-StoryCellKey $row)]=$row}
        foreach($row in $rooms){$newKeys[(Get-StoryCellKey $row)]=$row}
        $removed=@($oldKeys.Keys | Where-Object {!$newKeys.ContainsKey($_)} | Sort-Object)
        $added=@($newKeys.Keys | Where-Object {!$oldKeys.ContainsKey($_)} | Sort-Object)
        $lost=@(foreach($key in $oldKeys.Keys | Sort-Object){
            if(!$newKeys.ContainsKey($key)){continue}
            $before=$oldKeys[$key];$after=$newKeys[$key]
            foreach($field in 'BoundMovieSlots','RuntimeActors','Companions'){
                if(!$before.$field -or $before.$field -eq $after.$field){continue}
                $remaining=[Collections.Generic.List[string]]::new()
                foreach($slot in ($after.$field -split ' ')){
                    $remaining.Add(($field -eq 'RuntimeActors'?($slot -split '/',3)[0..1] -join '/':$slot))
                }
                foreach($slot in ($before.$field -split ' ')){
                    $lookup=$field -eq 'RuntimeActors'?($slot -split '/',3)[0..1] -join '/':$slot
                    if(!$remaining.Remove($lookup)){[pscustomobject]@{Cell=$key;Field=$field;Entry=$slot}}
                }
            }
        })
        $delta=[ordered]@{Key='副本/迷宫|任务|X|Y|基础图|层|地图';Removed=$removed;Added=$added;LostBindings=$lost}
        $delta | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath "$Output/room-changes.json" -Encoding utf8
    }
    $quests | Export-Csv "$Output/quests.csv" -Encoding utf8BOM -NoTypeInformation
    $rooms | Sort-Object Route,X,Y,Layer | Export-Csv "$Output/rooms.csv" -Encoding utf8BOM -NoTypeInformation
    $issues | Export-Csv "$Output/issues.csv" -Encoding utf8BOM -NoTypeInformation
    $orphanFindings | Export-Csv "$Output/orphan-subquests.csv" -Encoding utf8BOM -NoTypeInformation
    $groups | Export-Csv "$Output/groups.csv" -Encoding utf8BOM -NoTypeInformation
    $linked=@($quests | Where-Object {!$_.OrphanSubquest})
    $allStory=@($quests | Where-Object Grade -in 'epic','episode','sub','side')
    $story=@($allStory | Where-Object {!$_.OrphanSubquest})
    $summary=[ordered]@{
        Scope='静态资源关联和服务端目录检查，未模拟接取、进图、战斗、结算、交付或客户端播放。缺少直接绑定的项目可能另有专用处理。'
        Columns='Routes 为副本/迷宫。RuntimeActors 为行/模板/类型/假怪/阻塞。Movie 为电影/声明地图/场数。Destroy 为电影/场次/行或 code=模板/显示死亡/形态，场次和行从 0 起。BoundMovieSlots 为服务端实际绑定的电影/行。'
        Hashes=$hashes;StrictContentPins=[Serve100.Game.ResourcePins]::Strict;Index=$questPaths.Count;Rows=$quests.Count
        Classification='Index、Rows 和 Raw 开头的统计包含全部索引行。ClearMap 和 Story 系列统计排除缺父任务的 sub，仍可能含其他不可接项。'
        OrphanSubquests=$quests.Count-$linked.Count;OrphanFindings=$orphanFindings.Count
        RawClearMap=@($quests | Where-Object Type -eq 'clear map').Count
        RawStory=$allStory.Count;RawStoryClearMap=@($allStory | Where-Object Type -eq 'clear map').Count
        Unsupported=@($quests | Where-Object {$_.UnsupportedReason -or $_.Kind -eq 'Unsupported'}).Count
        ClearMap=@($linked | Where-Object Type -eq 'clear map').Count;MatchedClearMap=@($linked | Where-Object {$_.Type -eq 'clear map' -and $_.Routes}).Count
        Story=$story.Count;UnsupportedStory=@($story | Where-Object Kind -eq 'Unsupported').Count
        StoryClearMap=@($story | Where-Object Type -eq 'clear map').Count;MatchedStoryClearMap=@($story | Where-Object {$_.Type -eq 'clear map' -and $_.Routes}).Count
        Routes=$seen.Count;Rooms=$rooms.Count;DistinctMaps=$mapCache.Count;DistinctMovies=$movieCache.Count
        Findings=$issues.Count;QuestsForReview=@($issues.Quest | Sort-Object -Unique).Count
        CatalogMazeIssues=@($dng.UnavailableMainlineMazes | Select-Object Dungeon,Maze,Reason)
    }
    if($Baseline){$summary.RemovedRooms=$removed.Count;$summary.AddedRooms=$added.Count;$summary.LostBindings=$lost.Count}
    $summary | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$Output/summary.json" -Encoding utf8
    [pscustomobject]$summary
    $groups | Format-Table Mechanism,Quests,Findings
} finally {$pvf.Dispose()}
