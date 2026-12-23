using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Hope uses one guaranteed terminal-boss draw, not the ordinary equipment
// lottery. Monster cards have a separate owner and retain its PVF thresholds.
internal sealed class LocalOperationHopeDrops
{
    private readonly ImmutableDictionary<(int Job,int Branch),ImmutableArray<uint>> _personal;
    private readonly ImmutableArray<uint> _common;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _gear;
    private readonly LocalIndependentCardDropCatalog _cards;
    private readonly int _bonus;
    internal string Hash {get;}
    private LocalOperationHopeDrops(string hash,ImmutableDictionary<(int,int),ImmutableArray<uint>> personal,
        ImmutableArray<uint> common,ImmutableDictionary<uint,LocalItemTemplate> gear,LocalIndependentCardDropCatalog cards,int bonus)
        =>(Hash,_personal,_common,_gear,_cards,_bonus)=(hash,personal,common,gear,cards,bonus);

    internal static LocalOperationHopeDrops Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items,
        LocalIndependentDropCatalog? independent,LocalIndependentCardDropCatalog? cards)
    {
        if(independent is null||cards is null)throw new InvalidDataException("Missing Operation Hope independent drop tables");
        string list=resources.ReadText("etc/operationhopedroplist.etc",1024*1024);
        string excludes=resources.ReadText("etc/operationhopedroplist_exclude.etc",1024*1024);
        string info=resources.ReadText("etc/dungeonetc/operationhopedungeoninfo.etc",1024*1024);
        int bonus=LocalGameplayResourceText.Scalar(info,"current job bonus drop",-1);
        var denied=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(excludes,"exclude list"))
            .Select(v=>checked((uint)v)).ToHashSet();
        if(bonus is <0 or >100||denied.Count==0)throw new InvalidDataException("Invalid Operation Hope drop exclusions or bonus");
        var personal=ImmutableDictionary.CreateBuilder<(int,int),ImmutableArray<uint>>();
        foreach(string block in LocalGameplayResourceText.Blocks(list,"operation hope grow type"))
        {
            var row=LocalGameplayResourceText.Integers(block);
            if(row.Length<2||row[0] is <0 or >15||row[1] is <0 or >5||row.Skip(2).Any(v=>v<=0))
                throw new InvalidDataException("Malformed Operation Hope job row");
            var choices=row.Skip(2).Select(v=>(uint)v).Where(v=>!denied.Contains(v)).ToImmutableArray();
            if(!personal.TryAdd((row[0],row[1]),choices))throw new InvalidDataException("Duplicate Operation Hope job row");
        }
        var common=independent.HopePool(107005223);
        if(!common.SequenceEqual(independent.HopePool(107002892))||!common.SequenceEqual(independent.HopePool(107002807)))
            throw new InvalidDataException("Operation Hope boss pools differ");
        common=[..common.Where(id=>!denied.Contains(id))];
        var ids=personal.Values.SelectMany(row=>row).ToHashSet();
        if(common.IsEmpty||common.Any(id=>!ids.Contains(id)))throw new InvalidDataException("Operation Hope boss equipment is not in the job table");
        var gear=LocalMonsterDropItemTemplates.Prepare(resources,items,ids);
        if(gear.Count!=ids.Count||gear.Values.Any(t=>t.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)))
            throw new InvalidDataException("Operation Hope job item is not a prepared equipment template");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"Hope/v1:job-percent:{bonus}\n{list}\n{excludes}\n{independent.Hash}\n{cards.Hash}\n"
            +string.Join(',',gear.OrderBy(p=>p.Key).Select(p=>p.Value.ResourceHash)))));
        return new(hash,personal.ToImmutable(),common,gear,cards,bonus);
    }

    // The archive gives a bonus value but no scale. Use the matching local
    // reference's 12-percent branch, not an additional independent item.
    internal ImmutableArray<uint> Pool(int job,int grow,int roll)
        =>roll<_bonus&&_personal.TryGetValue((job,grow&15),out var row)&&!row.IsEmpty?row:_common;

    internal ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,
        LocalCharacter character,LocalDungeonEquipmentGenerationParameters? generation)
    {
        if(run.Definition is not {Id:LocalOperationHope.Dungeon,Difficulty:LocalOperationHope.Difficulty,Hope:not null} definition
            ||run.Gate!=LocalOperationHope.Gate||run.Room is not {} room||run.RunId==Guid.Empty||run.Phase!=LocalDungeonPhase.Ready
            ||run.CharacterId!=character.Id||run.DeadActors.Contains(actor)||!run.InitializedRooms.Contains((room.X,room.Y))
            ||!run.Visited.Contains((room.X,room.Y))||monster.Dummy||monster.AiScriptIndex is not null)return [];
        int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Operation Hope death is not a generated actor in this room");
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        if(monster is {Type:3,Code:107005223 or 107002892 or 107002807,Level:>=50 and <=100}
            &&LocalOperationHope.Terminal(definition,room))
        {
            var draw=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
            var pool=Pool(character.Job,character.Gameplay.Progression.GrowType,(int)draw.Next(100));
            var template=_gear[pool[(int)draw.Next((ulong)pool.Length)]];
            ushort durability=template.MaximumDurability;
            if(generation is {DamagedEquipmentRatio:<100}&&durability>0)
                durability=generation.RollInitialDurability(durability,draw.Next);
            rewards.Add(new(0,template,checked((uint)draw.Next(999999998)+1),durability));
        }
        rewards.AddRange(_cards.Roll(run,actor,monster));
        return rewards.ToImmutable();
    }
}

// Free-card items share the existing C46 frozen plan / C71 inventory transaction.
internal sealed record LocalOperationHopeCards(string Hash,LocalItemTemplate Fragment,LocalItemTemplate Extra,
    ImmutableArray<LocalDungeonClearRewardSource.RewardItem> Pool,uint ExtraCount)
{
    internal static LocalOperationHopeCards Prepare(PvfResourceProvider resources,string source,string sourceHash,LocalPvfItemTemplates items)
    {
        var table=LocalDungeonClearRewardSource.Parse(source,sourceHash,allowZeroTail:true).Native;
        var pool=table.DungeonIndexRewardRates.Where(r=>r is {DungeonType:76,DungeonIndex:LocalOperationHope.Dungeon,Variant:0})
            .SelectMany(r=>r.Items).ToImmutableArray();
        var extra=table.PrivilegeServiceRewardRates.Where(r=>r is {DungeonIndex:LocalOperationHope.Dungeon,Variant:0})
            .Select(r=>r.Item).ToArray();
        if(pool.IsEmpty||pool.Any(row=>row.Item!=10307917)||pool.Sum(row=>(long)row.Weight)!=10000
            ||extra is not [{Item:10307438,Weight:10000}])
            throw new InvalidDataException("Operation Hope clear or privilege reward is incomplete");
        var templates=LocalMonsterDropItemTemplates.Prepare(resources,items,[10307917,10307438]);
        if(templates.GetValueOrDefault(10307917u) is not {Kind:LocalItemKind.Stackable} normal
            ||templates.GetValueOrDefault(10307438u) is not {Kind:LocalItemKind.Stackable} bonus)
            throw new InvalidDataException("Operation Hope fragment templates are unavailable");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"HopeCard/v1:{sourceHash}:{normal.ResourceHash}:{bonus.ResourceHash}")));
        return new(hash,normal,bonus,pool,extra[0].Quantity);
    }

    internal ImmutableArray<LocalDungeonPaidCardItemReward> Items(uint draw,bool privilege)
    {
        static LocalDungeonPaidCardItemReward Stack(LocalItemTemplate template,uint count)
        {
            var grant=LocalGiftBoxRules.Grant(template,count,DateTimeOffset.UnixEpoch,0);
            return new(template,grant.Attributes,grant.Raw119,[]){StackCount=count};
        }
        foreach(var row in Pool)
        {
            if(draw<row.Weight)
            {
                var reward=Stack(Fragment,row.Quantity);
                return privilege?[reward,Stack(Extra,ExtraCount)]:[reward];
            }
            draw-=row.Weight;
        }
        throw new InvalidDataException("Operation Hope clear reward roll is outside the native range");
    }
}
