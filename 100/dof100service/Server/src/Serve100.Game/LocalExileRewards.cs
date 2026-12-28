using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalExileGrant(uint Item,uint Count);
public sealed record LocalExileChoice(uint Item,uint Weight,uint Count);
/// <summary>PVF 礼盒里的一个 [etc] 组：抽 Draws 次，每次按权重取一项。</summary>
public sealed record LocalExileGroup(byte Draws,ImmutableArray<LocalExileChoice> Choices);
public sealed record LocalExileCard(uint Weight,ImmutableArray<LocalExileGroup> Groups);

/// <summary>
/// 终图翻牌按 PVF（dungeonspecialreward.etc）抽 Rounds 轮基础牌，再抽一次护石；
/// Boss 掉落按典藏版实战模式表。两项每周各 CardLimit/BossLimit 次，三个模式共用。
/// 轮数取 double reward list，与奥兹玛同一规则；成品服终图结算和入包的密文长度与此吻合，概率未经成品服验证。
/// </summary>
public sealed record LocalExileRewards(byte Rounds,byte CardLimit,byte BossLimit,ImmutableArray<LocalExileCard> Cards,
    ImmutableArray<LocalExileChoice> Talismans,ImmutableArray<LocalExileCard> Boss,string Hash)
{
    public ImmutableArray<uint> Items=>Cards.Concat(Boss).SelectMany(c=>c.Groups).SelectMany(g=>g.Choices).Concat(Talismans)
        .Select(c=>c.Item).Distinct().ToImmutableArray();

    public ImmutableArray<LocalExileGrant> RollCards(Func<uint> random)
    {
        var result=ImmutableArray.CreateBuilder<LocalExileGrant>();
        for(int round=0;round<Rounds;round++)Open(Pick(Cards,c=>c.Weight,random),result,random);
        if(!Talismans.IsEmpty){var talisman=Pick(Talismans,c=>c.Weight,random);result.Add(new(talisman.Item,talisman.Count));}
        return result.ToImmutable();
    }
    public ImmutableArray<LocalExileGrant> RollBoss(Func<uint> random)
    {
        var result=ImmutableArray.CreateBuilder<LocalExileGrant>();
        if(!Boss.IsEmpty)Open(Pick(Boss,c=>c.Weight,random),result,random);
        return result.ToImmutable();
    }
    private static void Open(LocalExileCard card,ImmutableArray<LocalExileGrant>.Builder result,Func<uint> random)
    {
        foreach(var group in card.Groups)
            for(int draw=0;draw<group.Draws;draw++)
            {
                var hit=Pick(group.Choices,c=>c.Weight,random);
                result.Add(new(hit.Item,hit.Count));
            }
    }
    private static T Pick<T>(ImmutableArray<T> rows,Func<T,uint> weight,Func<uint> random)
    {
        long at=random()%rows.Sum(r=>(long)weight(r));
        foreach(var row in rows)if((at-=weight(row))<0)return row;
        throw new InvalidDataException("Exile reward weights are empty");
    }
}

public sealed record LocalExileBossDrop(ImmutableArray<LocalDungeonDropReward> Rewards,string Hash,LocalRewardReceipt Receipt);

public static class LocalExileRewardRules
{
    public const byte WeeklyRewards=2;
    private const string Card="exile-card:",Boss="exile-boss:";
    // 用掉的次数券抵一次。
    internal static LocalReceiptCount Cards(long week)=>new($"{Card}{week}:",$"{LocalExileTicketRules.Card}{week}:");
    internal static LocalReceiptCount Bosses(long week)=>new($"{Boss}{week}:",$"{LocalExileTicketRules.Boss}{week}:");
    private static byte Used(LocalAssetsSnapshot assets,LocalReceiptCount counter)
    {
        foreach(string key in assets.Receipts.Keys)counter.Observe(key);
        return counter.Bounded();
    }
    private static string Key(string prefix,Guid challenge,DateTimeOffset now)
        =>$"{prefix}{LocalOculusEntryRules.Periods(now).Week}:{challenge:N}";
    public static byte CardUsed(LocalAssetsSnapshot assets,DateTimeOffset now)=>Used(assets,Cards(LocalOculusEntryRules.Periods(now).Week));
    public static byte BossUsed(LocalAssetsSnapshot assets,DateTimeOffset now)=>Used(assets,Bosses(LocalOculusEntryRules.Periods(now).Week));
    // 同一场跨过周四 6 点也只给一次，所以按场次号查，不看周。
    private static bool Claimed(LocalAssetsSnapshot assets,string prefix,Guid challenge)
        =>assets.Receipts.Keys.Any(k=>k.StartsWith(prefix,StringComparison.Ordinal)&&k.EndsWith(challenge.ToString("N"),StringComparison.Ordinal));
    private static bool BossDue(LocalExileRewards rewards,LocalAssetsSnapshot assets,Guid challenge,DateTimeOffset now)
        =>challenge!=Guid.Empty&&BossUsed(assets,now)<rewards.BossLimit&&!Claimed(assets,Boss,challenge);
    private static LocalRewardReceipt Receipt(string prefix,Guid challenge,DateTimeOffset now,string input,IEnumerable<LocalExileGrant> items)
        =>new(Key(prefix,challenge,now),input,string.Join(',',items.Select(i=>$"{i.Item}x{i.Count}")));

    /// <summary>终图 Boss 死亡时落地的每周奖励；不适用时返回 null，由翻牌阶段补发进背包。</summary>
    public static LocalExileBossDrop? PlanDrop(LocalExileRules? rules,LocalExileState? state,LocalAccountSnapshot account,LocalChannelState? channel,
        LocalAssetsSnapshot assets,LocalDungeonState run,LocalDungeonRoom room,LocalDungeonMonster monster,int ordinary,
        Func<uint,LocalItemTemplate?> templates,Func<uint> random,DateTimeOffset now)
    {
        if(run.Gate!=LocalExileRules.Gate||monster is not {Type:3,Dummy:false}||run.Definition is not {} map||room.X!=map.BossX||room.Y!=map.BossY
            ||state is not {Phase:LocalExilePhase.Running}||state.RemainingSeconds(now)==0||!state.Current(account,channel)
            ||state.ActiveRun!=run.RunId||!state.Nodes.Any(n=>n.Kind==2&&n.Dungeon==map.Id)
            ||rules?.Modes.GetValueOrDefault(state.Mode)?.Rewards is not {} rewards||!BossDue(rewards,assets,state.Challenge,now))return null;
        var items=rewards.RollBoss(random);
        // 一次死亡最多 16 个地面物，普通掉落已占 ordinary 个、后面的材料最多 3 个；剩下的位置按最小的堆放得下全部奖励。
        int free=LocalDungeonDropRules.MaximumDropsPerDeath-3-ordinary;
        if(items.IsEmpty||free<items.Length)return null;
        uint pile=1;while(items.Sum(i=>(long)((i.Count+pile-1)/pile))>free)pile++;
        var drops=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var item in items)
        {
            if(templates(item.Item) is not {Kind:LocalItemKind.Stackable} template)return null;
            for(uint left=item.Count;left>0;left-=Math.Min(left,pile))drops.Add(new(0,template){StackCount=Math.Min(left,pile),PvfDungeonReward=true});
        }
        return new(drops.ToImmutable(),rewards.Hash,Receipt(Boss,state.Challenge,now,"exile:boss-drop",items));
    }

    /// <summary>翻牌奖励，外加没能落地的 Boss 奖励，一次写入。没有可发的返回 null。</summary>
    public static (LocalAssetsSnapshot Next,ImmutableArray<LocalExileGrant> Cards,LocalCharacter Character,long MailId)? PlanClear(LocalExileRewards rewards,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,Guid challenge,ILocalItemTemplates templates,Func<uint> random,DateTimeOffset now)
    {
        if(challenge==Guid.Empty||account.Selected is not {} character)throw new InvalidDataException("Missing exile challenge");
        var cards=CardUsed(assets,now)<rewards.CardLimit&&!Claimed(assets,Card,challenge)?rewards.RollCards(random):[];
        var boss=BossDue(rewards,assets,challenge,now)?rewards.RollBoss(random):[];
        var all=cards.AddRange(boss);
        if(all.IsEmpty)return null;
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        foreach(var group in all.GroupBy(i=>i.Item))
        {
            if(templates.Get(group.Key) is not {StackLimit:>0} row||row.TemplateId!=group.Key)
                throw new InvalidDataException("Exile reward template is unavailable: "+group.Key);
            for(uint left=checked((uint)group.Sum(i=>(long)i.Count));left>0;)
            {
                uint size=Math.Min(left,row.StackLimit);
                grants.Add(LocalGiftBoxRules.Grant(row,size,now));left-=size;
            }
        }
        var bossReceipt=boss.IsEmpty?null:Receipt(Boss,challenge,now,"exile:boss-bag",boss);
        var receipt=cards.IsEmpty?bossReceipt!:Receipt(Card,challenge,now,"exile:card",cards);
        var recipient=character with {Revision=checked(character.Revision+1)};
        long mailId=0;
        LocalAssetsSnapshot next;
        try{next=LocalAssetMutations.PlanChange(account,assets,[],grants.ToImmutable(),new(),receipt);}
        catch(InvalidDataException ex) when(ex.Message==LocalAssetMutations.DestinationFullReason
            ||ex.Data[nameof(LocalAssetLimitKind)] is LocalAssetLimitKind.Weight)
        {
            (recipient,mailId)=LocalMailboxRules.DeliverSemiRaid(recipient,receipt.Key,"流放者山脉通关奖励",grants.ToImmutable(),now);
            next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),receipt,recipient);
        }
        if(!cards.IsEmpty&&bossReceipt is not null)next=LocalReceiptAdditions.Append(next,bossReceipt);
        return (next,all,recipient,mailId);
    }
}
