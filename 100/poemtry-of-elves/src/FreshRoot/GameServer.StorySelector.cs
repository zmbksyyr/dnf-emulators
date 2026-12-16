using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public static class StorySelector
{
    // Town/area -> PVF world map. Each [dungeon] row holds ID, minimum level,
    // quest condition (0 completed, 1 in progress, 2 not completed), quest ID.
    private sealed record Rules(Dictionary<string,int> Areas, Dictionary<int,int[][]> Gates);
    private static readonly Lazy<Rules> Data = new(() =>
    {
        using var input = typeof(StorySelector).Assembly.GetManifestResourceStream("FreshRoot.story-selector.json")!;
        return JsonSerializer.Deserialize<Rules>(input)!;
    });

    public static int[] Available(GameSession s)
    {
        if (s.Selected == null || s.Phase != "Town" || s.SpecialRunKind != 0 ||
            !Data.Value.Areas.TryGetValue($"{s.Town}/{s.Area}",out int gate))
            return Array.Empty<int>();
        var complete = QuestCatalog.EffectiveCompleted(s.Selected).ToHashSet();
        var active = QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests).ToHashSet();
        var ids = new SortedSet<int>();
        foreach (var rule in Data.Value.Gates[gate])
        {
            if (s.Selected.Level < rule[1]) continue;
            uint quest = (uint)Math.Max(rule[3],0);
            bool allowed = rule[2] switch
            {
                0 => quest == 0 || complete.Contains(quest),
                1 => active.Contains(quest),
                2 => !complete.Contains(quest),
                _ => false
            };
            if (allowed) ids.Add(rule[0]);
        }
        var target=Preferred(s,active,ids,0);
        return ids.OrderByDescending(id=>id==target).ToArray();
    }

    private static uint Preferred(GameSession s,HashSet<uint> active,SortedSet<int> allowed,uint hint)
    {
        if(s.Selected==null || (hint!=0 && !active.Contains(hint)))return 0;
        var targets=new HashSet<uint>();
        foreach(uint id in SirocoQuestChain.RouteIds(active))
        {
            uint parent=EpicQuests.ParentOf(id);
            if(hint!=0 && id!=hint && parent!=hint && EpicQuests.ParentOf(hint)!=id)continue;
            if(parent!=0 && (!active.Contains(parent)||EpicQuests.QuestClearReady(s.Selected,parent)))continue;
            if(CharStore.WisdomReady(s.Selected,id) ||
                EpicQuests.IsHunt(id) && EpicQuests.HuntRemaining(s.Selected,id)==0 ||
                QuestCollectionDrops.Handles(id) && QuestCollectionDrops.Remaining(s.Selected,id)==0 ||
                EpicQuests.IsQuestClear(id) && EpicQuests.QuestClearReady(s.Selected,id))continue;
            var layout=SirocoQuestChain.ForQuest(id);
            if(layout==null || (parent==0?id:parent)>12301 || !allowed.Contains((int)layout.Dungeon))continue;
            targets.Add(layout.Dungeon);
        }
        return targets.Count==1?targets.First():0;
    }

    public static void RememberSelection(GameSession s,byte[] body)
    {
        // A second op15 naming a dungeon cancels the default-entry fallback.
        s.DefaultStorySelection=body.Length==4 && BitConverter.ToUInt32(body)==0 &&
            s.Phase=="Town" && s.Selected!=null && s.SpecialRunKind==0
            ? (s.Selected.Id,s.Town,s.Area,Environment.TickCount64+15000) : null;
    }

    public static (uint Dungeon,uint Hint) Resolve(GameSession s,byte[] body)
    {
        uint requested=BitConverter.ToUInt32(body);
        var pending=s.DefaultStorySelection;
        s.DefaultStorySelection=null;
        if(s.Selected==null || s.Phase!="Town" || s.SpecialRunKind!=0 || body.Length!=25)
            return (requested,0);
        var active=QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests).ToHashSet();
        uint hint=BitConverter.ToUInt32(body,16);
        if(hint!=0 && !active.Contains(hint))return (requested,0);
        if(s.PartyId!=0 || body[4]!=0 || requested==0)return (requested,hint);
        var allowed=new SortedSet<int>(Available(s));
        if(!allowed.Contains((int)requested))return (requested,hint);
        if(hint==0 && (pending is not {} p || p.Character!=s.Selected.Id || p.Town!=s.Town ||
            p.Area!=s.Area || p.Until<Environment.TickCount64 || requested!=allowed.Min ||
            SirocoQuestChain.ForDungeon(requested,active)!=null))return (requested,0);
        uint target=Preferred(s,active,allowed,hint);
        return (target==0?requested:target,hint);
    }
}

public sealed partial class GameServer
{
    private async Task SendStoryPermissionsAsync(Stream stream, GameSession s)
    {
        var ids = StorySelector.Available(s);
        if (ids.Length == 0) return;
        var packet = new List<byte>(2 + 5 * ids.Length);
        Wire.PutU16(packet, checked((ushort)ids.Length));
        foreach (int id in ids)
        {
            Wire.PutU32(packet, (uint)id);
            packet.Add(1);
        }
        await SendAsync(stream,s,0,5,packet.ToArray(),"story-selector-permissions5");
        _log.Write($"DIAG story-selector char={s.Selected.Id} town={s.Town}/{s.Area} permitted={string.Join(",",ids)}");
    }
}
