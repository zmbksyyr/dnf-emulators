#nullable enable
using System;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using Session = DNF115CN.Persistence.SqliteWindowActivityStore.Session;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115GuildClearCoins(Cn115PvfGuildHallRules rules, Cn115ShopInventory shop)
{
    public const uint Coin = 490011648u;

    public bool Settle(Session session, long account, string run, uint dungeon, bool eligible)
    {
        if (!session.SettleGuildClearCoin(account,run,dungeon,eligible,rules.LevelOrdinal,Deliver)) return false;
        if (!eligible || dungeon!=400002079u) return true;
        return session.SettleDaleSupply(account,run,dungeon,member=>Supply(session,run,member));
    }

    // [SERVER_POLICY] Solo Southern Dale is the local supply mission. The material explicitly
    // names Southern Dale. No PvP is simulated. An actual guild victory also earns honor items,
    // not points. Ten qualified runs cover the pinned first-site material requirements.
    private bool? Supply(Session session,string run,bool member)
    {
        const uint ticket=PvfGuildBaseCatalog.WarTicketItemId, honor=Cn115PersonalWar.Honor;
        var cost=PvfGameContent.Current?.GuildBase.Creation;
        if (cost is not {RequiredWarTickets:3500,RequiredWarPoints:6000})
            throw new InvalidDataException("Current Southern Dale supply costs unavailable");
        (uint Item,uint Count)[] rewards=member?[(ticket,350u),(honor,60u)]:[(ticket,350u)];
        if (rewards.Any(r=>shop.Reject(r.Item,allowQuest:true)!=null || shop.Destination(r.Item).Space!=0))
            throw new InvalidDataException("Current Southern Dale supply item unavailable");
        var plan=shop.Plan(session.Inventory(),rewards,allowQuestItems:true);
        if (plan==null) return null;
        foreach (var reward in rewards)
        {
            var creates=plan.NewItems.Where(g=>g.Item==reward.Item).ToArray();
            var updates=plan.Updates.Where(u=>u.Before.Item==reward.Item).ToArray();
            if (!session.Deliver($"dale:{run}:{reward.Item}",reward.Item,reward.Count,creates,updates)) return false;
        }
        return true;
    }

    private bool? Deliver(Session session, string key, uint item)
    {
        if (item != Coin) return false;
        if (shop.Reject(item,allowQuest:true) != null)
            throw new InvalidDataException("Current PVF guild coin cannot be granted");
        var plan = shop.Plan(session.Inventory(),new[]{(item,1u)},allowQuestItems:true);
        return plan == null ? null : session.Deliver(key,item,1u,plan.NewItems,plan.Updates);
    }
}
