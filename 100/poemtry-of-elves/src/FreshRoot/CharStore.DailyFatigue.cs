using System;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.IO;

namespace FreshRoot;

public sealed partial class CharStore
{
    // China time 06:00, independent of the server machine's timezone.
    public static string FatigueDay(DateTimeOffset now)
        => now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    public static string NormalizeFatigueState(string state,DateTimeOffset now)
    {
        var json=JsonNode.Parse(state)!.AsObject();string today=FatigueDay(now);
        string previous=json["fatigue_day"]?.GetValue<string>();
        if(previous!=null&&string.CompareOrdinal(previous,today)>=0)return state;
        int limit=Math.Clamp(json["fatigue_limit"]?.GetValue<int>()??156,0,65535);
        // Legacy states without a reset date keep their saved balance on migration.
        // Only a known older date authorizes a daily refill.
        if(previous!=null||json["fatigue"]==null)json["fatigue"]=limit;
        if(previous!=null)QuestSeries.ResetDaily(json);
        json["fatigue_day"]=today;return json.ToJsonString();
    }
    public CharRow RefreshDailyFatigue(CharRow expected,DateTimeOffset now)
    {
        string state=NormalizeFatigueState(expected.StateJson,now);
        return state==expected.StateJson?expected:CommitCharacterState(expected,state);
    }
}

public sealed partial class GameServer
{
    private async Task RefreshDailyFatigueAsync(Stream stream,GameSession s)
    {
        if(s.Selected==null||s.Account!=s.Selected.AccountId)return;
        var now=DateTimeOffset.UtcNow;
        if(CharStore.NormalizeFatigueState(s.Selected.StateJson,now)==s.Selected.StateJson)return;
        var updated=_store.RefreshDailyFatigue(s.Selected,now);
        if(updated==null||updated.StateJson==s.Selected.StateJson)return;
        s.Selected=updated;int at=s.Roster.FindIndex(c=>c.Id==updated.Id);if(at>=0)s.Roster[at]=updated;
        await SendAsync(stream,s,0,36,FatiguePacketFor(s),"daily-fatigue-reset");
        // A non-empty N528 only replaces listed items. Clear yesterday before sending today's counts.
        await SendAsync(stream,s,0,528,new byte[]{0,0,0},"daily-potion-reset528");
        var uses=DailyPotionUses(updated);
        if(uses[0]!=0)await SendAsync(stream,s,0,528,uses,"daily-potion-current528");
        await SendAsync(stream,s,0,342,QuestSnapshot(s, updated),"daily-completed342",compressed:true);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,updated),"daily-progress561");
        await SendAsync(stream,s,0,21,Packets.QuestList(updated.Level,QuestCatalog.GuidanceOffers(updated)),"daily-available21");
    }
}

