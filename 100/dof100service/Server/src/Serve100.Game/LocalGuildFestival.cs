using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalGuildFestivalProgress? GuildFestival {get;init;}
}

// The festival ticket's [accept mission] points to an event QST. It has no hand-in NPC.
public sealed record LocalGuildFestivalMission(ushort Quest,int Level,uint Dungeon,uint Reward,uint Count);
public interface ILocalGuildFestivalCatalog { LocalGuildFestivalMission? FestivalMission {get;} }
public sealed record LocalGuildFestivalProgress(long Day,int Bought=0,int Dances=0,long LastDance=0,
    int Plays=0,int Boxes=0,LocalGuildFestivalMission? Mission=null,uint MissionGuild=0);
public sealed record LocalGuildRpsRoom(ushort Number,ushort Owner,string Name,long Day,ImmutableArray<ushort> Guests,
    bool Started=false,int Turn=0,int Wins=0,long ReadyMs=0,int Paid=0)
{
    public bool Contains(ushort id)=>Owner==id||Guests.Contains(id);
}
public sealed record LocalGuildFestivalHall(long Revision=0,long DanceUntil=0,ushort Number=0,LocalGuildRpsRoom? Room=null);
public readonly record struct LocalGuildFestivalKey(uint Guild,long Created);
public interface ILocalGuildFestivalStore
{
    Task<LocalGuildFestivalHall> ReadGuildFestivalAsync(LocalGuildFestivalKey key,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareGuildFestivalAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter actor,LocalAssetsSnapshot next,LocalGuildFestivalKey key,LocalGuildFestivalHall? hall,CancellationToken token);
}

public static class LocalGuildFestival
{
    public const uint Merchant=400001132,Shop=400000117,Dance=490015900,Ticket=490015901,Rps=490015909;
    public const uint DanceBox=490015902,QuestBox=490015903,VictoryBox=490015938;
    public static readonly ImmutableArray<uint> Templates=[Dance,Ticket,Rps,DanceBox,QuestBox,VictoryBox];
    public const int Rounds=20,DailyGames=3,DailyBoxes=5;
    public static bool Lobby(LocalCharacter c)=>c is {Town:8,Area:0 or 1 or >=4 and <=11};
    public static int Outcome(int hand,int rival)=>hand==rival?1:(hand+2)%3==rival?2:3;
    public static LocalGuildFestivalMission? ActiveMission(LocalCharacter c,DateTimeOffset now)
        =>c.Gameplay.GuildFestival is {Mission:{} mission} p && p.Day==LocalCashPurchaseLimits.DayStart(now)
            &&LocalFestivalCalendar.Active(2528,now.ToUnixTimeSeconds())?mission:null;

    internal static (LocalCharacter Actor,long Mail) Award(LocalCharacter c,string key,string title,uint reward,
        uint count,Func<uint,LocalItemTemplate?> items,DateTimeOffset now)
    {
        var template=items(reward)??throw new InvalidDataException("公会庆典奖励模板缺失。");
        var grant=LocalGiftBoxRules.Grant(template,count,now);
        var mail=LocalMailboxRules.DeliverSideEvent(c.Id,c.Gameplay.Mailbox,key,
            new("希曼·斯特拉",title,"请领取公会庆典奖励。",0,[grant]),now);
        if(!mail.Created)throw new InvalidDataException("公会庆典奖励已投递。");
        return(c with {Gameplay=c.Gameplay with {Mailbox=mail.Next}},mail.MailId);
    }

    // Commit at the existing dungeon-clear boundary, together with the death receipt.
    public static (LocalCharacter Actor,LocalAssetsSnapshot Assets,long Mail) Clear(LocalCharacter actor,
        LocalAssetsSnapshot assets,LocalDungeonState run,string death,Func<uint,LocalItemTemplate?>? items,DateTimeOffset now)
    {
        if(run is not {Gate:37,DungeonCleared:true,Definition:{GuildOwner:>0} dungeon}
            ||ActiveMission(actor,now) is not {} mission||mission.Dungeon!=dungeon.Id
            ||actor.Gameplay.GuildFestival is not {} p||p.MissionGuild!=dungeon.GuildOwner||items==null)
            return(actor,assets,0);
        string key=$"guild-festival:quest:{mission.Quest}:{run.RunId:N}";
        if(assets.Receipts.ContainsKey(key))return(actor,assets,0);
        // 庆典信只有一份附件。满箱时保留任务供下次通关，不能回滚本次领主击杀和掉落。
        var mailbox=actor.Gameplay.Mailbox;
        if(LocalMailboxRules.ActiveCount(mailbox)>=100||LocalMailboxRules.ActiveRows(mailbox)>=255)
            return(actor,assets,0);
        var (next,mail)=Award(actor,key,"公会庆典 · 永恒殿堂",mission.Reward,mission.Count,items,now);
        next=next with {Gameplay=next.Gameplay with {GuildFestival=p with {Mission=null,MissionGuild=0}}};
        return(next,LocalReceiptAdditions.Append(assets,new(key,$"{p.MissionGuild}:{mission.Dungeon}",death)),mail);
    }
}
