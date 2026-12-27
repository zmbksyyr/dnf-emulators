using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalStormLaneCleanupRule(byte Index,ImmutableArray<byte> Prerequisites,string Hash);
public sealed record LocalStormLaneArrivalRule(byte Boss,ImmutableArray<byte> Targets,string Hash);
public sealed record LocalStormLaneCleanupProof(byte Index,ImmutableArray<ushort> Prerequisites,string Hash)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Arrival {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool PlayerAttributed {get;init;}
}
public sealed record LocalStormLaneEntryInput(string Policy,ushort Character,Guid RunId,uint Requested,uint Dungeon,uint Seed,string ResourceHash);

public static class LocalStormLaneRules
{
    public const int Gate=182,RecentCount=7;
    public const string Policy="LocalStormLaneRoutes/v2",LegacyPolicy="LocalStormLaneNormalRoutes/v1",
        CleanupVersion="TrustedLocalClientStormLaneCleanup/v1",ArrivalVersion="TrustedLocalClientStormLaneArrival/v1",
        AttributedCleanupVersion="TrustedLocalClientStormLaneAttributedCleanup/v1";
    public static readonly ImmutableArray<uint> NormalIds=[100000003,..Enumerable.Range(100000008,131).Select(id=>(uint)id)];
    public static readonly ImmutableArray<uint> HiddenIds=[..Enumerable.Range(100000139,12).Select(id=>(uint)id)];
    public static readonly ImmutableArray<uint> AllIds=[..NormalIds,..HiddenIds];
    public static bool Hidden(uint id)=>id is >=100000139 and <=100000150;
    public static bool Supported(uint id)=>id==100000003||id is >=100000008 and <=100000150;
    // 精灵之诗 55c2dfa：每段第二房的指定怪物，隐藏路线由普利昂替代第二段。
    private static readonly ImmutableArray<(uint Map,uint Code)> OreSpawns=[
        (100000092,5000),(100000092,50001),(100000097,56134),(100000102,56139),
        (100000107,69035),(100000112,109010180),(100000117,56804),(100000122,253),
        (100000127,50072),(100000132,56113),(100000137,109010271),(100000142,109010270),(100000147,61347)];
    public const int MaterialDenominator=10000;
    private const int GuideStoneChance=8000;
    public static readonly string MaterialHash=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
        "StormMaterials/v2;first-spawn-per-code;"+string.Join(';',OreSpawns.Select(s=>$"{s.Map}:{s.Code}"))
        +$";hidden:100000218:109010261;{LocalAmalgamation.Iolite}x1;boss:{LocalDungeonCompletionRewardRules.TimeGuideStone}x1:{GuideStoneChance}/{MaterialDenominator}")));

    public static ImmutableArray<(uint Item,int Chance)> MaterialSources(LocalDungeonDefinition dungeon,LocalDungeonRoom room,int index)
    {
        if(!Supported(dungeon.Id)||dungeon.DisableDrops||dungeon.Difficulty!=4||dungeon.DifficultyDropItems.Length!=5)return [];
        var monster=room.Monsters[index];
        if(monster.Dummy||!monster.BlocksRoom||monster.AiScriptIndex is not null)return [];
        var permitted=dungeon.DifficultyDropItems[4];
        bool boss=monster.Type==3&&dungeon.IsBossRoom(room);
        bool ore=OreSpawns.Contains((room.MapId,monster.Code));
        if(ore)
        {
            // 107、122 各有两只同编号怪。按地图放置顺序判定，不依赖击杀顺序。
            for(int i=0;i<index;i++)
                if(room.Monsters[i].Code==monster.Code){ore=false;break;}
        }
        else if(boss&&Hidden(dungeon.Id)&&room.MapId==100000218&&monster.Code==109010261)ore=true;
        bool guide=boss&&permitted.Contains(LocalDungeonCompletionRewardRules.TimeGuideStone);
        if(ore&&permitted.Contains(LocalAmalgamation.Iolite))
            return guide?[(LocalAmalgamation.Iolite,MaterialDenominator),(LocalDungeonCompletionRewardRules.TimeGuideStone,GuideStoneChance)]
                :[(LocalAmalgamation.Iolite,MaterialDenominator)];
        return guide?[(LocalDungeonCompletionRewardRules.TimeGuideStone,GuideStoneChance)]:[];
    }
    public static bool Allowed(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=96
        &&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12172)!=0;
    public static string EntryKey(Guid run)=>$"storm-lane-entry:{run:N}";
    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var expected=new LocalStormLaneEntryInput(Policy,run.CharacterId,run.RunId,run.RequestedDungeon,run.Definition!.Id,run.Seed,run.Definition.ResourceHash);
        if(!assets.Receipts.TryGetValue(EntryKey(run.RunId),out var receipt)||receipt.Key!=EntryKey(run.RunId)
            ||receipt.Input!=JsonSerializer.Serialize(expected)||receipt.Result!="admitted"||!receipt.Grants.IsEmpty
            ||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Storm Lane admission is not durably committed");
    }
    public static ImmutableArray<uint> Recent(LocalAssetsSnapshot assets)
        =>assets.Receipts.Values.Where(receipt=>receipt.Key.StartsWith("storm-lane-entry:",StringComparison.Ordinal))
            .OrderByDescending(receipt=>receipt.Revision).Take(RecentCount).Select(receipt=>
            {
                var input=JsonSerializer.Deserialize<LocalStormLaneEntryInput>(receipt.Input)
                    ??throw new InvalidDataException("Storm Lane entry history is incomplete");
                if(receipt.Key!=EntryKey(input.RunId)||input.RunId==Guid.Empty||input.Policy is not (Policy or LegacyPolicy)||input.Character!=assets.CharacterId
                    ||!Supported(input.Requested)||!Supported(input.Dungeon)||!Hash(input.ResourceHash)||receipt.Result!="admitted"
                    ||input.Policy==LegacyPolicy&&(Hidden(input.Requested)||Hidden(input.Dungeon))
                    ||!receipt.Grants.IsEmpty||receipt.Revision<=0||receipt.Revision>assets.Revision)
                    throw new InvalidDataException("Storm Lane entry history differs from its admission receipt");
                return input.Dungeon;
            }).ToImmutableArray();
    public static uint Choose(ImmutableArray<uint> permitted,LocalAssetsSnapshot assets,uint seed,byte hiddenRouteRate)
    {
        var recent=Recent(assets);
        uint[] candidates=permitted.Where(Supported).Where(id=>!recent.Contains(id)).Distinct().Order().ToArray();
        if(candidates.Length==0)throw new InvalidDataException("Storm Lane has no qualified route outside its recent history");
        uint[] ordinary=candidates.Where(id=>!Hidden(id)).ToArray(),hidden=candidates.Where(Hidden).ToArray();
        if(hidden.Length==0)return ordinary[seed%(uint)ordinary.Length];
        if(ordinary.Length==0)return hidden[seed%(uint)hidden.Length];
        var family=seed%100<hiddenRouteRate?hidden:ordinary;
        return family[(seed/100)%(uint)family.Length];
    }
    public static bool Matches(LocalDungeonDeathCommand report)=>!report.GmAuthorized&&LocalDungeonCombatRules.BodyMatches(report)
        &&report.ReportedOwnerKey==ushort.MaxValue&&report.CompleteBody.Length==74&&report.CompleteBody[68] is 0 or 7;
    public static bool MatchesCleanup(LocalDungeonDeathCommand report,ushort player)
    {
        if(Matches(report))return true;
        if(report.GmAuthorized||player is 0 or ushort.MaxValue||report.ReportedOwnerKey!=player
            ||!LocalDungeonCombatRules.BodyMatches(report))return false;
        var body=report.CompleteBody.AsSpan();
        if(body[30]==0||body[68+14*body[30]]!=0)return false;
        // Map 100000118 also reports the dummy's own 0211 row before the
        // player's 0111 row. Never accept self damage alone as player credit.
        for(int i=0;i<body[30];i++)
        {
            var row=body.Slice(31+14*i,14);
            ushort kind=BinaryPrimitives.ReadUInt16LittleEndian(row),actor=BinaryPrimitives.ReadUInt16LittleEndian(row[2..]);
            bool self=i==0&&body[30]==2&&kind==0x0211&&actor==report.ActorKey;
            if(!self&&(kind!=0x0111||actor!=player))return false;
            if(BinaryPrimitives.ReadUInt64LittleEndian(row[4..])==0||BinaryPrimitives.ReadUInt16LittleEndian(row[12..])==0)return false;
        }
        return true;
    }
    public static string SourceVersion(LocalStormLaneCleanupProof proof)=>proof.Arrival?ArrivalVersion:
        proof.PlayerAttributed?AttributedCleanupVersion:CleanupVersion;
    public static bool IsArrival(LocalDungeonState run,LocalDungeonRoom room,int index,LocalDungeonDeathCommand report)
        =>Hidden(run.Definition!.Id)&&room.StormArrival?.Targets.Contains(checked((byte)index))==true
            &&Matches(report)&&report.CompleteBody[68]==0;
    public static LocalStormLaneCleanupProof Prepare(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        LocalDungeonRoom room,ushort actor,LocalDungeonDeathCommand report)
    {
        int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(IsArrival(run,room,index,report))
        {
            var arrival=room.StormArrival!;ValidateArrival(run,room,arrival);
            if(!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null
                ||account.Selected is not {Gameplay.Initialized:true} player||player.Gameplay.Progression.Hp==0
                ||!run.InitializedRooms.Contains((room.X,room.Y))||report.ActorKey!=actor)
                throw new InvalidDataException("Prion arrival cleanup requires its loaded living owner");
            return new(checked((byte)index),[],arrival.Hash){Arrival=true};
        }
        var rule=room.StormCleanup??throw new InvalidDataException("Storm Lane has no bound cleanup action");
        ValidateRule(run,room,rule);
        ushort first=LocalDungeonNavigation.ActorBase(run);
        if(!Supported(run.Definition!.Id)||actor!=first+rule.Index||!MatchesCleanup(report,run.CharacterId)||report.ActorKey!=actor
            ||!run.Current(account)||!assets.Current(account)||run.Phase!=LocalDungeonPhase.Ready||run.Death is not null
            ||account.Selected is not {Gameplay.Initialized:true} character||character.Gameplay.Progression.Hp==0
            ||!run.InitializedRooms.Contains((room.X,room.Y))
            ||room.Monsters[rule.Index] is not {Dummy:true,Type:3})
            throw new InvalidDataException("Storm Lane cleanup does not name its loaded dummy actor");
        var dependencies=rule.Prerequisites.Select(index=>checked((ushort)(first+index))).ToImmutableArray();
        foreach(ushort dependency in dependencies)
        {
            if(!run.DeadActors.Contains(dependency))throw new LocalCinematicAwaitingBossException();
            _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,false);
        }
        return new(rule.Index,dependencies,rule.Hash){PlayerAttributed=report.ReportedOwnerKey!=ushort.MaxValue};
    }
    public static void ValidateCommitted(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,
        LocalDungeonDeathReceiptInput input,LocalDungeonDeathReceiptResult result,LocalRewardReceipt receipt)
    {
        var proof=input.StormCleanup??throw new InvalidDataException("Storm Lane cleanup proof is absent");
        if(proof.Arrival)
        {
            var arrival=room.StormArrival??throw new InvalidDataException("Prion arrival binding is absent");
            ValidateArrival(run,room,arrival);
            ushort firstArrival=LocalDungeonNavigation.ActorBase(run with {Room=room});
            var report=new LocalDungeonDeathCommand(input.Actor,ushort.MaxValue,Convert.FromBase64String(input.Body).ToImmutableArray());
            if(input.Source!=LocalDungeonCombatRules.Source||input.Version!=ArrivalVersion||input.Class!=1||input.Opcode!=39
                ||proof.PlayerAttributed||proof.Hash!=arrival.Hash||proof.Index!=input.Actor-firstArrival||!arrival.Targets.Contains(proof.Index)
                ||proof.Prerequisites.IsDefault||!proof.Prerequisites.IsEmpty||!IsArrival(run,room,proof.Index,report)
                ||input.Dummy||input.Type!=0||input.AiScriptIndex is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
                ||input.ScriptTerminal is not null||input.SummonedActor is not null||input.ExperienceAward!=0||result.ExperienceAward!=0
                ||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null||result.MaterialPolicy is not null||!receipt.Grants.IsEmpty)
                throw new InvalidDataException("Prion arrival cleanup differs from its zero-reward bound SET HP action");
            return;
        }
        var rule=room.StormCleanup??throw new InvalidDataException("Storm Lane cleanup binding is absent");
        ValidateRule(run,room,rule);
        ushort first=LocalDungeonNavigation.ActorBase(run with {Room=room});
        byte[] body=Convert.FromBase64String(input.Body);
        ushort owner=body.Length>=6?BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4)):(ushort)0;
        if(!Supported(input.Dungeon)||input.Source!=LocalDungeonCombatRules.Source||input.Version!=SourceVersion(proof)||input.Class!=1||input.Opcode!=39
            ||proof.PlayerAttributed!=(owner!=ushort.MaxValue)
            ||proof.Index!=rule.Index||proof.Hash!=rule.Hash||!Hash(proof.Hash)||input.Actor!=first+rule.Index
            ||proof.Prerequisites.IsDefault||!proof.Prerequisites.SequenceEqual(rule.Prerequisites.Select(index=>checked((ushort)(first+index))))
            ||!input.Dummy||input.Type!=3||input.AiScriptIndex is not null||input.CleanupBossActor!=0||input.CompanionActor!=0
            ||input.ScriptTerminal is not null||input.SummonedActor is not null||input.ExperienceAward!=0||result.ExperienceAward!=0
            ||!result.Drops.IsEmpty||result.DropRuleHash.Length!=0||result.QuestDrop is not null||result.MaterialPolicy is not null||!receipt.Grants.IsEmpty
            ||!MatchesCleanup(new(input.Actor,owner,body.ToImmutableArray()),input.Character))
            throw new InvalidDataException("Storm Lane cleanup differs from its zero-reward resource binding");
        foreach(ushort dependency in proof.Prerequisites)
        {
            _=LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,dependency,false);
            var before=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,dependency)];
            if(before.Revision>=receipt.Revision)throw new InvalidDataException("Storm Lane cleanup precedes its room dependencies");
        }
    }
    private static void ValidateArrival(LocalDungeonState run,LocalDungeonRoom room,LocalStormLaneArrivalRule rule)
    {
        if(run.Definition is not {Difficulty:4,EntryFatigueCost:8,RoomFatigueCost:0} definition||!Hidden(definition.Id)
            ||room.MapId!=100000218||room.X!=definition.BossX||room.Y!=definition.BossY||rule.Boss>=room.Monsters.Length
            ||room.Monsters[rule.Boss] is not {Code:109010261,Type:3,Dummy:false,AiScriptIndex:null}
            ||!Hash(rule.Hash)||rule.Targets.IsDefault||rule.Targets.Length!=6
            ||!rule.Targets.SequenceEqual(Enumerable.Range(0,room.Monsters.Length).Where(index=>index!=rule.Boss).Select(index=>checked((byte)index)))
            ||rule.Targets.Any(index=>room.Monsters[index] is not {Code:63035 or 63036,Type:0,Dummy:false,AiScriptIndex:null}))
            throw new InvalidDataException("Prion arrival binding differs from its generated native room");
    }
    private static void ValidateRule(LocalDungeonState run,LocalDungeonRoom room,LocalStormLaneCleanupRule rule)
    {
        if(run.Definition is not {Difficulty:4,EntryFatigueCost:8,RoomFatigueCost:0} definition||!Supported(definition.Id)
            ||rule.Index>=room.Monsters.Length||room.Monsters[rule.Index] is not {Dummy:true,Type:3}
            ||!Hash(rule.Hash)||rule.Prerequisites.IsDefault
            ||!rule.Prerequisites.SequenceEqual(Enumerable.Range(0,room.Monsters.Length).Where(index=>index!=rule.Index).Select(index=>checked((byte)index))))
            throw new InvalidDataException("Storm Lane cleanup binding has an invalid generated actor shape");
    }
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
