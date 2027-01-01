using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// The death freezes values, not a bag slot or UID. The latter are allocated by C43.
public sealed record LocalWeiyangGround(uint Template,ulong Options,ulong Values)
{
    [JsonIgnore] public byte List=>LocalWeiyangTicket.Find(Template) is null?(byte)47:(byte)48;
    private ushort FirstSlot=>List==47&&!LocalWeiyangOdd.Real(Template)?(ushort)100:(ushort)0;
    public bool Accepts(ushort slot)=>slot>=FirstSlot&&slot<FirstSlot+100;
    [JsonIgnore] public bool Valid
    {
        get
        {
            var core=Core(FirstSlot);
            return List==47?LocalWeiyangOdd.Complete(core)
                :Values==0&&new LocalWeiyangCompass(0,Template,"ground",core.ToImmutableArray()).Usable;
        }
    }
    private byte[] Core(ushort slot)
    {
        var core=new byte[153];
        BinaryPrimitives.WriteUInt16LittleEndian(core,slot);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),Template);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),List==47?50000u:1u);
        if(List==47&&LocalWeiyangOdd.Sealable(Template))core[13]=1;
        BinaryPrimitives.WriteUInt64LittleEndian(core.AsSpan(128),List==47?Options|Values<<32:Options);
        return core;
    }
    public LocalWeiyangRow Grant(ImmutableArray<LocalWeiyangRow> rows)
    {
        ushort slot=FirstSlot;
        while(Accepts(slot)&&rows.Any(r=>r.List==List&&r.Slot==slot))slot++;
        if(!Valid||!Accepts(slot))throw new InvalidDataException("Invalid or full Weiyang inventory");
        return new(List,slot,Template,Guid.NewGuid().ToString("N"),Core(slot).ToImmutableArray(),"dungeon");
    }
}

public sealed record LocalWeiyangDropTable(LocalWeiyangData Data,LocalWeiyangTicket Ticket,
    ImmutableHashSet<uint> Common,ImmutableHashSet<uint> Follower)
{
    public string Hash=>Data.Hash;

    // instancebuff.etc 173..178：额外掉落机会，按百分比累加，每条单独判定。
    internal static int ExtraRolls(ulong options,uint item,Random random)
    {
        int extra=0;
        foreach(byte option in LocalWeiyangCompassCore.Lines(options))
        {
            int percent=option switch
            {
                173 or 174 when LocalWeiyangTicket.Find(item) is null&&!IsFragment(item)=>option==173?25:50,
                175 or 176 when LocalWeiyangTicket.Find(item) is not null=>option==175?25:50,
                177 or 178 when IsFragment(item)=>option==177?25:50,
                _=>0
            };
            if(percent>0&&random.Next(100)<percent)extra++;
        }
        return extra;
    }
    internal static bool IsFragment(uint item)=>LocalWeiyangReturn.Fragments.Contains(item);

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,LocalDungeonRoom room,ushort actor,
        LocalDungeonMonster monster,LocalAssetsSnapshot assets)
    {
        if(run.Gate!=LocalWeiyangRules.Gate||run.PartyMemberCount is <1 or >4
            ||run.PartyMemberCount>1&&(!Ticket.Party||run.PartyActors.Count!=run.PartyMemberCount||!run.PartyActors.Contains(run.CharacterId))
            ||run.Definition is not {Difficulty:1,DisableDrops:true,UsesOrdinaryMonsterDrops:false} definition||definition.Id!=Ticket.Dungeon
            ||!assets.Receipts.TryGetValue($"weiyang-entry:{run.RunId:N}",out var paid)
            ||paid.Result!="admitted"||paid.Revision<=0||paid.Revision>assets.Revision)
            throw new InvalidDataException("Missing Weiyang admission");
        var floor=Data.Floor(Ticket.Floor);
        bool boss=room.X==definition.BossX&&room.Y==definition.BossY&&monster is {Type:3,BlocksRoom:true,Dummy:false};
        var groups=Ticket.Special?[]:boss?(Ticket.Party?floor.Boss:floor.Boss.Add(floor.Tickets))
            :monster.Type==2&&LocalWeiyangRules.IsVillain(monster.Code)?floor.Villain
            :monster.Type==2&&Follower.Contains(monster.Code)?floor.Follower
            :monster.Type==0&&Common.Contains(monster.Code)?floor.Common:[];
        // 同一次入场的同一个生成物在事务回滚后重试也得到同一选择。
        var random=new Random(unchecked((int)(run.Seed^(uint)actor*0x9E3779B9u^(run.PartyMemberCount>1?(uint)run.CharacterId<<16:0u))));
        var items=new List<uint>();
        foreach(var group in groups)
        {
            // 权重以十万为满：超过的部分是必掉次数，不足的部分是空手。
            const int scale=100000;
            int total=group.Sum(row=>row.Weight);
            if(total<=0)continue;
            uint Pick(int roll)
            {
                foreach(var row in group)if((roll-=row.Weight)<0)return row.Item;
                return 0;
            }
            int count=total/scale+(random.Next(scale)<total%scale?1:0);
            for(int i=0;i<count;i++)
            {
                uint item=Pick(random.Next(total));
                items.Add(item);
                for(int extra=ExtraRolls(definition.WeiyangOptions,item,random);extra>0;extra--)
                    if(Pick(random.Next(Math.Max(total,scale))) is not 0 and var bonus)items.Add(bonus);
            }
        }
        foreach(var rule in Data.Independent.GetValueOrDefault(monster.Code,[]))
        {
            if(random.Next(1000000)>=rule.Chance)continue;
            for(int i=0;i<rule.Copies;i++)items.Add(rule.Pool[LocalWeiyangData.Draw(random,rule.Pool.Select(r=>r.Weight).ToArray())].Item);
        }
        // 退回的损坏司南只能补打，不再掉新司南（台湾版 CharStore.MiangLoot 同）。
        if(Ticket.Broken)items.RemoveAll(item=>LocalWeiyangTicket.Find(item) is not null);
        return items.Select(item=>
        {
            if(LocalWeiyangTicket.Find(item) is not null)
                return new LocalDungeonDropReward(0){Weiyang=new(item,Data.CreateCompass(item,random),0)};
            var (options,values)=Data.CreateOdd(item,Ticket.Floor,random);
            return new LocalDungeonDropReward(0){Weiyang=new(item,options,values)};
        }).ToImmutableArray();
    }
}
