using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class StoryQuestObjects
{
    // Current PVF [hunt enemy] kind 3 intersected with each quest layout's
    // [passive object] entries. Only accept as many reports as placed per room.
    private static readonly Dictionary<(uint Quest,uint Dungeon,uint Map,uint Code),int> Placements = new()
    {
        [(13602, 4000, 11211, 37080)] = 1,
        [(3735, 102, 76511, 16111)] = 2,
        [(3735, 102, 76511, 16112)] = 2,
        [(3735, 102, 76512, 16111)] = 5,
        [(3735, 102, 76512, 16112)] = 4,
        [(3735, 102, 76513, 16111)] = 3,
        [(3735, 102, 76513, 16112)] = 4,
        [(3735, 102, 76514, 16111)] = 5,
        [(3735, 102, 76514, 16112)] = 4,
        [(3735, 102, 76515, 16111)] = 3,
        [(3735, 102, 76515, 16112)] = 4,
        [(3735, 102, 76516, 16111)] = 3,
        [(3735, 102, 76516, 16112)] = 3,
        [(3735, 102, 76517, 16111)] = 2,
        [(3735, 102, 76517, 16112)] = 2,
        [(3735, 102, 76518, 16111)] = 3,
        [(3735, 102, 76518, 16112)] = 3,
        [(3545, 84, 92390, 8453)] = 3,
        [(3545, 84, 92391, 8963)] = 6,
        [(3545, 84, 92391, 8453)] = 4,
        [(3545, 84, 92394, 8963)] = 7,
        [(3545, 84, 92396, 8963)] = 7,
        [(3146, 3, 76131, 13099)] = 1,
        [(3347, 61, 76331, 109001851)] = 1,
        [(3627, 516, 91734, 109000551)] = 1,
        [(3205, 25, 53493, 80458)] = 1,
        [(3210, 27, 53508, 80456)] = 1,
        [(3258, 152, 70092, 69268)] = 1,
        [(3446, 146, 53627, 80454)] = 1,
        [(3455, 157, 70224, 18568)] = 1,
        [(3455, 157, 70226, 18568)] = 1,
        [(3455, 157, 70228, 18568)] = 1,
        [(3455, 157, 70222, 18568)] = 1,
        [(3455, 157, 70229, 18568)] = 2,
        [(3519, 80, 92190, 8824)] = 1,
        [(3519, 80, 92191, 8824)] = 2,
        [(3519, 80, 92193, 8824)] = 1,
        [(3519, 80, 92194, 8824)] = 1,
        [(3519, 80, 92195, 8824)] = 2,
        [(3519, 80, 92197, 8824)] = 1,
        [(3519, 80, 92198, 8824)] = 1,
        [(3519, 80, 92199, 8824)] = 2,
        [(3519, 80, 92200, 8824)] = 5,
        [(3577, 87, 57857, 10199)] = 3,
        [(3577, 87, 57851, 10197)] = 5,
        [(3577, 87, 57852, 10197)] = 2,
        [(3577, 87, 57857, 10197)] = 1,
        [(3577, 87, 57851, 10198)] = 4,
        [(3577, 87, 57852, 10198)] = 3,
        [(3577, 87, 57857, 10198)] = 3,
        [(3646, 74, 91902, 10624)] = 8,
        [(3646, 74, 91909, 10624)] = 2,
        [(3646, 74, 91904, 10624)] = 3,
        [(3646, 74, 91905, 10624)] = 3,
        [(3646, 74, 91906, 10624)] = 5,
        [(3646, 74, 91907, 10624)] = 6,
        [(3738, 102, 76532, 16120)] = 7,
        [(3738, 102, 76533, 16120)] = 5,
        [(3738, 102, 76534, 16120)] = 4,
        [(3738, 102, 76535, 16120)] = 6,
        [(3738, 102, 76536, 16120)] = 5,
        [(3738, 102, 76537, 16120)] = 15,
        [(3739, 102, 76541, 16100)] = 1,
        [(3739, 102, 76542, 16101)] = 1,
        [(3739, 102, 76546, 16132)] = 1,
        [(5947, 291100293, 292105332, 109034854)] = 4,
        [(5947, 291100293, 292105333, 109034854)] = 3,
        [(5947, 291100293, 292105334, 109034854)] = 1,
        [(5947, 291100293, 292105335, 109034854)] = 3,
        [(5947, 291100293, 292105336, 109034854)] = 1,
        [(5947, 291100293, 292105337, 109034854)] = 2,
        [(5947, 291100293, 292105338, 109034854)] = 4,
        [(5947, 291100293, 292105339, 109034854)] = 3,
        [(5964, 291100308, 59594, 109022849)] = 2,
        [(5964, 291100308, 59595, 109022849)] = 1,
        [(5964, 291100308, 59596, 109022849)] = 1,
        [(5964, 291100308, 59597, 109022849)] = 7,
        [(5964, 291100308, 59598, 109022849)] = 1,
        [(5964, 291100308, 59599, 109022849)] = 1,
        [(5964, 291100308, 59600, 109022849)] = 2,
        [(5964, 291100308, 59601, 109022849)] = 1,
        [(5964, 291100308, 59602, 109022849)] = 2,
        [(5964, 291100308, 59603, 109022849)] = 1,
    };
    private static readonly HashSet<uint> Quests = Placements.Keys.Select(k=>k.Quest).ToHashSet();
    public static bool Handles(uint quest) => Quests.Contains(quest);
    public static int Limit(uint quest,uint dungeon,uint map,uint code) =>
        Placements.GetValueOrDefault((quest,dungeon,map,code));
}

public sealed partial class GameServer
{
    private async Task<bool> HandleStoryObjectAsync(Stream stream,GameSession s,uint code,byte[] body)
    {
        uint quest=s.SirocoChainQuest;
        if(s.DungeonId==4000 && s.MapId==11211 && code==37080)quest=13602;
        // Gold Cave 3260 ends on a quest dummy, not an enemy death.
        // Keep it out of Placements: the hunt counts real enemies in earlier rooms.
        if (quest == 3260 && s.DungeonId == 153 && s.MapId == 70107 && code == 69291)
        {
            if (body.Length < 6 || s.Phase != "Dungeon" || s.SettlementStarted ||
                !CurrentPlayer(s) || s.Selected == null || !s.AcceptedQuests.Contains(quest) ||
                !CharStore.GetAcceptedQuests(s.Selected).Contains(quest) ||
                CharStore.GetCompletedQuests(s.Selected).Contains(quest)) return true;
            uint left = EpicQuests.HuntRemaining(s.Selected, quest);
            if (left == 0) await TryClearStorySceneAsync(stream, s, quest);
            _log.Write($"DIAG gold-cave-terminal id={s.Selected.Id} quest={quest} remaining={left} started={s.SettlementStarted}");
            return true;
        }
        int limit=StoryQuestObjects.Limit(quest,s.DungeonId,s.MapId,code);
        if(limit==0)return false;
        // A scripted object reports its 32-bit template in op39, without
        // a monster actor. It must never grant kill EXP, drops or kill credit.
        if(body.Length<6 || s.Phase!="Dungeon" || !CurrentPlayer(s) || s.SettlementStarted ||
           !s.AcceptedQuests.Contains(quest) || !CharStore.GetAcceptedQuests(s.Selected).Contains(quest) ||
           !QuestCatalog.CharacterEligible(s.Selected,quest)) return true;
        var key=(s.MapId,code);
        int seen=s.StoryObjectReports.GetValueOrDefault(key);
        if(seen>=limit)return true;
        // PVF [enemy reward item] kind 3 uses object templates, not monster actors.
        if (quest is 3735 or 3545)
        {
            if (BitConverter.ToUInt16(body,4)!=ushort.MaxValue) return true;
            var grants=_store.GrantQuestCollections(s.Selected,s.DungeonId,s.DungeonDifficulty,code,kind:3,
                growthActive: PremiumActive(s, PremiumContracts.GrowthType, DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                    helperActive: PremiumActive(s, PremiumContracts.ServiceKey(PremiumContracts.QuestHelperSlot), DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            if (grants.Row==null || grants.Updates.Count==0) return true;
            ApplyTicketRow(s,grants.Row);
            s.StoryObjectReports[key]=seen+1;
            foreach(var change in grants.Updates)
                await SendAsync(stream,s,0,14,Packets.UpdateItem14(change.Slot,change.Item,change.Count),"story-collection-object14");
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"story-collection-object561");
            _log.Write($"DIAG story-collection-object quest={quest} map={s.MapId} code={code} count={seen+1}/{limit}");
            return true;
        }
        // Alternative objectives are credited to their child quest. Never
        // mark the parent complete or award its rewards before turn-in.
        uint child=quest switch {3146=>3157u,3347=>3425u,3627=>3682u,_=>0u};
        if(child!=0){
            if(!EpicQuests.RequiredSubs(quest).Contains(child))return true;
            var saved=_store.CompleteQuests(s.Account,s.Selected.Id,new[]{child}).Row;
            if(saved==null)return true;
            ApplyTicketRow(s,saved);
            s.AcceptedQuests.Remove(child);
            s.StoryObjectReports[key]=seen+1;
            await SendAsync(stream,s,0,342,QuestCatalog.Completed(saved),"story-child342",compressed:true);
            await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(saved,s.AcceptedQuests),saved),"story-child561");
            if(EpicQuests.QuestClearReady(saved,quest))await TryClearStorySceneAsync(stream,s,quest);
            return true;
        }
        var result=_store.RecordEpicHuntKill(s.Selected,s.DungeonId,code,quest);
        if(result.Row==null)return true;
        if(result.Changed)ApplyTicketRow(s,result.Row);
        s.StoryObjectReports[key]=seen+1;
        uint remaining=EpicQuests.HuntRemaining(s.Selected,quest);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests),s.Selected),"story-object561");
        // Replaying a quest with saved progress still needs a fresh terminal
        // report. Populated boss rooms continue to use the combat clear path.
        _log.Write($"DIAG story-object quest={quest} map={s.MapId} code={code} remaining={remaining}");
        if(remaining==0 && quest!=13602)await TryClearStorySceneAsync(stream,s,quest);
        return true;
    }

    // Cinematics 2843 and 2863 end in CHANGE MAP. The new rooms contain
    // a destroyed copy of the boss and a clear dummy respectively.
    private static (uint Boss, uint End, ushort Actor) StoryEndLayer(GameSession s) =>
        (s.SirocoChainQuest,s.DungeonId) switch {
            (3858,193) => (70484,70487,477),
            (3984,312) => (76979,76989,461),
            (3991,313) => (77037,77038,0), // scene starts on map load
            _ => default
        };

    private async Task TryClearStorySceneAsync(Stream stream,GameSession s,uint quest)
    {
        if(s.Phase!="Dungeon" || s.SettlementStarted || !CurrentPlayer(s) ||
           s.SirocoChainQuest!=quest || !s.AcceptedQuests.Contains(quest) ||
           SirocoQuestChain.ForQuest(quest) is not {} layout ||
           layout.Dungeon!=s.DungeonId)return;
        var end=StoryEndLayer(s);
        if(end.End!=0){
            if(layout.Boss!=end.Boss || s.MapId!=end.End || !s.LayerSceneConfirmed ||
               !s.LoadedStoryRooms.Contains(end.Boss) || !s.LoadedStoryRooms.Contains(end.End) ||
               (end.Actor!=0 && !s.LayerBossConfirmed))return;
        }else if(layout.Boss!=s.MapId || Packets.RoomMonsterCount(s.MapId)!=0)return;
        s.SettlementStarted=true;
        await ReviveClearedPartyAsync(s);
        await SendAsync(stream,s,0,31,new byte[1],"story-scene-clear31");
    }
}
