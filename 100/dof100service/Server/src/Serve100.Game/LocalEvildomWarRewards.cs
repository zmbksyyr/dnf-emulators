using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>evildomwar.etc [reward group items] 的一行：牌型、标志、物品（0 表示没有）、数量、权重。</summary>
public sealed record LocalEvildomWarRewardRow(byte Kind,byte Flag,uint Item,uint Count,int Weight);
public sealed record LocalEvildomWarGrant(byte Kind,uint Item,uint Count)
{
    public bool Open {get;init;}
}
public sealed record LocalEvildomWarBooster(uint Item,int Weight,uint Count);
internal sealed record LocalEvildomWarNativePlan(LocalAssetsSnapshot Assets,LocalTalismanState State,
    ImmutableArray<LocalTalismanRow> Added,ImmutableArray<LocalEvildomWarGrant> Visible);

/// <summary>
/// 各奖励组和牌型分别掷万分位。-1 及未配置的尾部概率都不发奖。
/// </summary>
public static class LocalEvildomWarRewards
{
    public static ImmutableArray<LocalEvildomWarGrant> Roll(ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>> groups,Func<uint> random)
    {
        var result=ImmutableArray.CreateBuilder<LocalEvildomWarGrant>();
        foreach(var group in groups)
        foreach(var kind in group.GroupBy(r=>r.Kind).OrderBy(g=>g.Key))
        {
            var rows=kind.ToArray();
            int at=(int)(random()%10000);
            foreach(var hit in rows)
            {
                if((at-=hit.Weight)>=0)continue;
                if(hit.Item!=0&&hit.Count!=0)result.Add(new(hit.Kind,hit.Item,hit.Count){Open=hit.Flag==1});
                break;
            }
        }
        return result.ToImmutable();
    }

    internal static ImmutableArray<LocalEvildomWarGrant> OpenBoosters(ImmutableArray<LocalEvildomWarGrant> rewards,
        LocalEvildomWarRules rules,Func<uint> random)
    {
        var opened=ImmutableArray.CreateBuilder<LocalEvildomWarGrant>();
        foreach(var reward in rewards)
        {
            if(!reward.Open||!rules.Boosters.TryGetValue(reward.Item,out var choices)){opened.Add(reward);continue;}
            int total=choices.Sum(r=>r.Weight);
            for(int n=0;n<reward.Count;n++)
            {
                int at=(int)(random()%(uint)total);
                var hit=choices.First(row=>(at-=row.Weight)<0);
                opened.Add(rules.PrepareBooster?.Invoke(hit.Item) is not null?new(reward.Kind,hit.Item,hit.Count)
                    :new(reward.Kind,reward.Item,1));
            }
        }
        return opened.ToImmutable();
    }

    internal static LocalEvildomWarNativePlan? PlanNative(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Guid challenge,
        ImmutableArray<LocalEvildomWarGrant> rewards,ILocalItemTemplates templates,DateTimeOffset now,
        ILocalTalismanCatalog catalog,ImmutableArray<LocalTalismanRow> rows,Func<uint> random)
    {
        var bag=ImmutableArray.CreateBuilder<LocalEvildomWarGrant>();
        var visible=ImmutableArray.CreateBuilder<LocalEvildomWarGrant>();
        var list=rows.ToList();
        try
        {
            foreach(var reward in rewards)
            {
                if(!reward.Open||catalog.Box(reward.Item) is not {} box){bag.Add(reward);visible.Add(reward);continue;}
                for(int i=0;i<reward.Count;i++)
                {
                    var row=catalog.Rules.DrawSemiRaidBox(list,box,account.Selected!,random);
                    visible.Add(new(reward.Kind,row.Template,1));
                }
            }
            if(rows.Length==list.Count)return null;
            var display=visible.ToImmutable();
            var (_,planned,_)=Plan(account,assets,challenge,bag.ToImmutable(),templates,now,display);
            return new(planned,new(account.OwnerGuid,account.Epoch,account.Selected!.Id,list.ToImmutableArray()),
                list.Skip(rows.Length).ToImmutableArray(),display);
        }
        catch(LocalTalismanException){return null;}
        catch(InvalidDataException ex) when(Full(ex)){return null;}
    }

    private static bool Full(InvalidDataException ex)=>ex.Message==LocalAssetMutations.DestinationFullReason
        ||ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight;

    // 终图只落一次护石重锻材料，护石符文在翻牌时发放，不另抽第二份。
    public const uint BossMaterial=LocalTalismanRules.RefineShard;
    public static LocalExileBossDrop? PlanDrop(LocalEvildomWarState? state,LocalAccountSnapshot account,LocalChannelState? channel,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,LocalDungeonMonster monster,int ordinary,
        Func<uint,LocalItemTemplate?> templates,DateTimeOffset now)
    {
        if(run.Gate!=LocalEvildomWarRules.Gate||monster is not {Type:3,Dummy:false}||run.Definition is not {} map
            ||room.X!=map.BossX||room.Y!=map.BossY||ordinary>=LocalDungeonDropRules.MaximumDropsPerDeath-3
            ||state is not {Phase:LocalEvildomWarPhase.Running}||!state.Current(account,channel)||!state.FinalOpen
            ||state.ActiveRun!=run.RunId||state.ActiveRun==Guid.Empty||state.ActiveDungeon!=map.Id||state.RemainingSeconds(now)<=0
            ||!state.Nodes.Any(n=>n.Dungeon==map.Id&&n.Kind==4&&!n.Cleared)
            ||!LocalEvildomWarAdmission.Paid(assets,state)||templates(BossMaterial) is not {Kind:LocalItemKind.Stackable,TemplateId:BossMaterial} template)
            return null;
        string key=$"evildom-boss:{state.Challenge:N}";
        if(assets.Receipts.ContainsKey(key))return null;
        return new([new LocalDungeonDropReward(0,template){StackCount=1,PvfDungeonReward=true}],template.ResourceHash,
            new(key,$"evildom:{map.Id}:{run.RunId:N}",$"{BossMaterial}x1"));
    }

    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long MailId) Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,Guid challenge,
        ImmutableArray<LocalEvildomWarGrant> rewards,ILocalItemTemplates templates,DateTimeOffset now,
        ImmutableArray<LocalEvildomWarGrant>? display=null)
    {
        var grants=rewards.Select(r=>LocalGiftBoxRules.Grant(templates.Get(r.Item)
            ??throw new InvalidDataException("Evildom reward template is unavailable: "+r.Item),r.Count,now)).ToImmutableArray();
        string key="evildom-war:"+challenge.ToString("N");
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Evildom reward is already granted");
        var receipt=new LocalRewardReceipt(key,"evildom-war:clear",string.Join(',',(display??rewards).Select(r=>$"{r.Kind}:{r.Item}x{r.Count}")));
        var character=account.Selected! with {Revision=checked(account.Selected!.Revision+1)};
        try{return (character,LocalAssetMutations.PlanChange(account,before,[],grants,new(),receipt),0);}
        catch(InvalidDataException ex) when(display is null&&Full(ex))
        {
            // 整组用原始快照改走一封邮件；不重抽，也不保留已规划的部分入包项。
            var (recipient,id)=LocalMailboxRules.DeliverSemiRaid(character,key,"魔界大战通关奖励",grants,now);
            return (recipient,LocalAssetMutations.PlanChange(account,before,[],[],new(),receipt,recipient),id);
        }
    }
}
