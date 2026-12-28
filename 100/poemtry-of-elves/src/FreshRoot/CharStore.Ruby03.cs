#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    private const string RubyStateKey03="ruby_floors_03";

    internal static bool RubyUnlocked03(CharRow row) =>
        row.Level>=100 && QuestCatalog.EffectiveCompleted(row).Contains(12408u) &&
        !GetAcceptedQuests(row).Any(q=>q is 12404u or 12405u or 12406u);

    private static JsonObject? RubyState03(JsonObject root,string week) =>
        root[RubyStateKey03] is JsonObject state && state["week"]?.GetValue<string>()==week ?
            state : null;

    internal static int RubyCleared03(CharRow row,string week)
    {
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var state=RubyState03(root,week);
        if (state==null && root[RubyStateKey03] is JsonObject prior &&
            string.CompareOrdinal(prior["week"]?.GetValue<string>(),week)>0) return -1;
        return state?["cleared"]?.GetValue<int>() ?? 0;
    }

    internal static bool RubyReceipt03(CharRow row,RubyFloor03.Run run,bool settled)
    {
        if (row.Id!=run.Character || row.AccountId!=run.Account) return false;
        var state=RubyState03(JsonNode.Parse(row.StateJson)!.AsObject(),run.Week);
        if (state==null) return false;
        return settled
            ? ReadCount(state,"cleared")==run.Floor && state["entry"]==null &&
              state["settled"]?.GetValue<string>()==run.Receipt
            : ReadCount(state,"cleared")==run.Floor-(run.IsTomb ? 0 : 1) &&
                state["entry"]?.GetValue<string>()==run.Receipt;
    }

    // 每周四 06:00 独立按角色重算。只在确实进入时更新周标记，一次提交疲劳和本次凭据。
    // 普通层 [minimum enter fatigue] 1，[use fatigue only start dungeon] 2。
    internal CharRow? EnterRuby03(CharRow row,RubyFloor03.Run run,DateTimeOffset now,RubyFloor03.Run? previous)
    {
        if (run.IsTomb) return EnterRubyTomb(row,run,now,previous);
        if (row.Id!=run.Character || row.AccountId!=run.Account || !RubyUnlocked03(row) ||
            run.Week!=DungeonCountsWeek(now) || RubyCleared03(row,run.Week)!=run.Floor-1 ||
            RubyFloor03.Next(run.Floor-1)!=run.Route.Dungeon ||
            previous!=null && (previous.Week!=run.Week || previous.Floor+1!=run.Floor ||
                !RubyReceipt03(row,previous,settled:true))) return null;
        var root=JsonNode.Parse(NormalizeFatigueState(row.StateJson,now))!.AsObject();
        var state=RubyState03(root,run.Week);
        if (state==null)
        {
            state=new JsonObject { ["week"]=run.Week,["cleared"]=0 };
            root[RubyStateKey03]=state;
        }
        if (state["entry"]?.GetValue<string>()==run.Receipt ||
            state["settled"]?.GetValue<string>()==run.Receipt) return null;
        int fatigue=ReadCount(root,"fatigue");
        if (fatigue<1) return null;
        root["fatigue"]=Math.Max(0,fatigue-RubyFloor03.Cost);
        state.Remove("portal");
        state["entry"]=run.Receipt;
        return CommitCharacterState(row,root.ToJsonString());
    }

    // 本次通关与箱子写在一起，结算重试不会多进一层或重新抽奖。跨周按实际入层周归档。
    internal CharRow? CompleteRuby03(CharRow row,RubyFloor03.Run run)
    {
        if (run.IsTomb) return CompleteRubyTomb(row,run);
        if (row.Id!=run.Character || row.AccountId!=run.Account ||
            run.Floor is <1 or >60 || RubyFloor03.Next(run.Floor-1)!=run.Route.Dungeon ||
            !RubyFloor03.ValidBox(run.Floor,run.Box)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        var state=RubyState03(root,run.Week);
        if (state==null) return null;
        int done=ReadCount(state,"cleared");
        if (done==run.Floor && RubyReceipt03(row,run,true))
        {
            run.Portal=(uint)ReadCount(state,"portal");
            return row;
        }
        if (state["entry"]?.GetValue<string>()!=run.Receipt || done+1!=run.Floor) return null;
        state.Remove("entry");
        state["cleared"]=run.Floor;
        state["settled"]=run.Receipt;
        if (run.Week!=DungeonCountsWeek(DateTimeOffset.UtcNow)) return null;
        if (run.Box==0 && run.Floor<6) return CommitCharacterState(row,root.ToJsonString());
        lock (_gate)
        {
            var chest=RubyChestFor03(row.AccountId,run.Week,out var raw,out var ledger);
            var updated=row with { StateJson=root.ToJsonString() };
            // An older run finishing after another character started a new week
            // cannot replace that week's box list or receive a box for the new week.
            if (chest==null) return null;
            if (chest.Earned.Any(p=>p.Character==row.Id && p.Floor==run.Floor)) return null;
            if (run.Box!=0)
                chest=chest with { Earned=[..chest.Earned,new RubyPrize03(row.Id,run.Floor,run.Box)] };
            var next=RubyFloor03.OfferTomb(run.Floor,ReadCount(state,"lastPortal"),chest.Kind,chest.Appear);
            if (next.Portal!=0)
            {
                state["portal"]=(int)next.Portal;
                state["lastPortal"]=run.Floor;
                updated=row with { StateJson=root.ToJsonString() };
            }
            var saved=SaveRubyChest03(row,raw,ledger,updated,chest with { Kind=next.Kind,Appear=next.Value });
            if (saved!=null) run.Portal=next.Portal;
            return saved;
        }
    }

    // 旧条目没有 Source/Tomb/Spent，保持普通层来源 0。1、2 是伪墓的两次掉箱，3 是合成品。
    internal sealed record RubyPrize03(int Character,int Floor,int Item,int Source=0,uint Tomb=0,bool Spent=false);
    internal sealed record RubyChest03(string Week,RubyPrize03[] Earned,RubyPrize03[] Taken,int Kind=0,int Appear=0);
    internal sealed record RubyOffer03(string Account,int Viewer,string Week,RubyPrize03[] Earned,RubyPrize03[] Taken,int Kind,int Appear)
    {
        public bool Unlimited { get; init; }
        internal int Remaining => Unlimited ? int.MaxValue : Math.Max(0,RubyWeeklyLimit03-Taken.Length);
        // 来源格是本周入匣顺序。已领格从不重新分配给后面的同品级箱。
        internal bool Available(int index) => (uint)index<(uint)Earned.Length && !Earned[index].Spent &&
            !Taken.Contains(Earned[index]);
    }
    private const int RubyWeeklyLimit03=5;

    // Caller holds _gate. The persisted order is the order of earning, even
    // when two characters earned the same grade on the same floor.
    private RubyChest03? RubyChestFor03(string account,string week,out string? raw,out AdventureLedger ledger)
    {
        raw=AdventureRead(account);
        ledger=Ledger(raw);
        var prior=ledger.Ruby;
        if(prior==null || string.CompareOrdinal(prior.Week,week)<0) return new(week,[],[]);
        return prior.Week==week ? prior : null;
    }

    private CharRow? SaveRubyChest03(CharRow row,string? raw,AdventureLedger ledger,CharRow updated,RubyChest03 chest)
    {
        if(chest.Week!=DungeonCountsWeek(DateTimeOffset.UtcNow)) return null;
        ledger.Ruby=chest;
        return AdventureSave(row,updated,raw,ledger);
    }

    internal RubyOffer03? RubyOfferFor03(CharRow viewer)
    {
        string week=DungeonCountsWeek(DateTimeOffset.UtcNow);
        var chest=RubyChestFor03(viewer.AccountId,week,out _,out _);
        return chest==null?null:new(viewer.AccountId,viewer.Id,week,chest.Earned,chest.Taken,chest.Kind,chest.Appear){Unlimited=UnlimitedEntries};
    }

    internal CharRow? ClaimRuby03(CharRow viewer,RubyOffer03 offered,IReadOnlyList<int> slots)
    {
        if (offered.Account!=viewer.AccountId || offered.Viewer!=viewer.Id ||
            slots.Count is <1 or >RubyWeeklyLimit03 || slots.Count>offered.Remaining ||
            slots.Distinct().Count()!=slots.Count || slots.Any(i=>!offered.Available(i)))
            return null;
        lock (_gate)
        {
            if (offered.Week!=DungeonCountsWeek(DateTimeOffset.UtcNow)) return null;
            var chest=RubyChestFor03(viewer.AccountId,offered.Week,out var raw,out var ledger);
            if (chest==null || (!UnlimitedEntries && chest.Taken.Length+slots.Count>RubyWeeklyLimit03) ||
                !chest.Earned.SequenceEqual(offered.Earned) || !chest.Taken.SequenceEqual(offered.Taken)) return null;
            var selected=slots.Select(i=>offered.Earned[i]).ToArray();
            if (selected.Distinct().Count()!=slots.Count) return null;
            var bag=GetInventory(viewer);
            foreach (var prize in selected)
            {
                if (!RubyFloor03.ValidPrize(prize) ||
                    !PlaceInBag(viewer,bag,prize.Item,1,out var grant,gear:false) ||
                    LockedInBag(viewer,grant.Slot)) return null;
            }
            var written=WriteReceivedItems(viewer,viewer.StateJson,bag);
            if (written==null || offered.Week!=DungeonCountsWeek(DateTimeOffset.UtcNow)) return null;
            return SaveRubyChest03(viewer,raw,ledger,viewer with { StateJson=written },
                chest with { Taken=[..chest.Taken,..selected] });
        }
    }
}
