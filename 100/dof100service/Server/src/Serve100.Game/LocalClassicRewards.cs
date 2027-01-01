using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalClassicPrize(bool Prey,bool Single,string Hash,
    ImmutableArray<LocalRaidRewards.Booster> Boxes,LocalItemTemplate Song)
{
    public LocalRaidTrophyPool? TrophyPool {get;init;}
    public ImmutableDictionary<uint,int> FieldSeconds {get;init;}=ImmutableDictionary<uint,int>.Empty;
    // 同队共用通关号，按收件人独立抽取。重放同一笔结算时仍是同一份奖励。
    public ImmutableArray<LocalAssetGrant> Draw(Guid run,uint dungeon,ushort recipient,DateTimeOffset now)
        =>LocalRaidRewards.Draw(Boxes,FormattableString.Invariant($"Classic/{recipient}"),run,dungeon,Hash,now);
}

public static partial class LocalMailboxRules
{
    public static (LocalMailboxState Next,long MailId,bool Created) DeliverClassic(LocalCharacter actor,string key,
        LocalSystemMailDraft draft,DateTimeOffset now)
        =>DeliverCore(actor.Id,actor.Gameplay.Mailbox,key,draft,checked((uint)now.ToUnixTimeSeconds()),false,true);
}

public static class LocalClassicRewards
{
    internal sealed record SongCredit(long SongWeek,uint Songs);
    internal static bool IsFinalMap(uint id)=>id is 5356 or 291100339 or 291100364 or 291100397 or 5003;
    public static string Name(LocalClassicRaidRun run)=>run.Prey?"普雷·伊希斯":"超时空漩涡";
    public static bool InLobby(LocalChannelState? channel,LocalClassicRaidRun run)=>run.Prey
        ?channel is {Ready:true,Kind:LocalChannelKind.Prey,Position:{Town:59,Area:>=2 and <=5}}
        :channel is {Ready:true,Kind:LocalChannelKind.Fiendwar,Position:{Town:57} point}&&(run.Single?point.Area is >=33 and <=43:point.Area is >=2 and <=31);
    internal const string ClearPrefix="classic-raid:clear:v1:";
    public static string Key(Guid id)=>$"{ClearPrefix}{id:N}";
    private static string Prefix(LocalClassicRaidRun run)=>run.Prey?"prey":"fiendwar";
    public static string Daily(LocalClassicRaidRun run,DateTimeOffset now)
        =>FormattableString.Invariant($"{Prefix(run)}:day:{LocalOculusEntryRules.Periods(now).Day}");
    public static string Weekly(LocalClassicRaidRun run,DateTimeOffset now,int n)
        =>FormattableString.Invariant($"{Prefix(run)}:week:{LocalRaid.WeeklyReceiptPeriod(now)}:{n}");
    // prey.etc / fiendwar.etc 的 [WEEKLY CLEAR COUNT]，由 LocalDungeonCatalog.ClassicPrize 解析。
    public static byte PreyWeeklyLimit {get;private set;}=2;
    public static byte FiendwarWeeklyLimit {get;private set;}=2;
    public static void SetWeeklyLimit(bool prey,long value)
    {
        if(value is <1 or >255)throw new InvalidDataException("Classic raid weekly clear limit is outside 1..255");
        if(prey)PreyWeeklyLimit=(byte)value;else FiendwarWeeklyLimit=(byte)value;
    }
    public static byte WeeklyLimit(LocalClassicRaidRun run)=>run.Prey?PreyWeeklyLimit:FiendwarWeeklyLimit;
    public static int NextWeeklyOrdinal(LocalClassicRaidRun run,LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        int limit=WeeklyLimit(run);
        for(int n=1;n<limit;n++)if(!assets.Receipts.ContainsKey(Weekly(run,now,n)))return n;
        return limit;
    }

    internal static (LocalRaidState,LocalCharacter,LocalAssetsSnapshot,long) Complete(LocalRaidState? raid,
        LocalDungeonState run,LocalCharacter actor,LocalAssetsSnapshot assets,string death,TimeProvider time,ImmutableArray<LocalAbaddonHistory> history)
    {
        if(raid is not {ValidClassic:true,Classic:{} current,Timer:{Running:true} timer}
            ||run is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,Death:null,Definition:{} map,Room:{} room}
            ||run.Gate!=current.Gate||run.CharacterId!=actor.Id||run.RunId==Guid.Empty
            ||!run.InitializedRooms.Contains((room.X,room.Y))||!map.IsBossRoom(room)
            ||!LocalDungeonCombatRules.RoomCleared(run,room)||!assets.Receipts.ContainsKey(death))
            throw new InvalidDataException("Missing classic raid boss clear");
        var key=Key(run.RunId);
        if(current.LastRun==run.RunId&&assets.Receipts.ContainsKey(key))return (raid,actor,assets,0);
        var now=time.GetUtcNow();
        int elapsed=timer.Elapsed(time);
        if(run.FiendWave is {} wave&&(elapsed>=wave.End||!current.Forces.Contains(wave)))
            throw new InvalidDataException("Fiend War wave has left this encounter");
        if(!LocalRaid.CanClear(raid,assets,now)||assets.Receipts.ContainsKey(key)
            ||current.LastRun!=Guid.Empty&&!assets.Receipts.ContainsKey(Key(current.LastRun)))
            throw new InvalidDataException("Classic raid progress does not match the previous committed clear");
        if(current.Prey&&current.Cleared.Contains(map.Id)
            &&(raid.PaidEntry!=current.Ticket||current.Towers?.Owner!=actor.Id||run.PartyMemberCount!=1))
            throw new InvalidDataException("Prey reinforcement requires the original solo admission");
        var next=current.Clear(map.Id,run.RunId,elapsed);
        (actor,assets,long mail)=Credit(next,map.Id,map.ClassicReward,actor,assets,now,elapsed,raid.Key,actor.Id,history,raid.PaidEntry);
        return (raid with {Classic=next},actor,assets,mail);
    }

    internal static (LocalCharacter,LocalAssetsSnapshot,long) Credit(LocalClassicRaidRun next,uint dungeon,
        LocalClassicPrize? reward,LocalCharacter actor,LocalAssetsSnapshot assets,DateTimeOffset now,int elapsed,uint team,ushort winner,
        ImmutableArray<LocalAbaddonHistory> history,uint paidEntry=0)
    {
        long mail=0;
        long week=LocalOculusEntryRules.Periods(now).Week;
        uint songs=0;
        var key=Key(next.LastRun);
        if(next.Finished)
        {
            if(reward is null||reward.Prey!=next.Prey||reward.Single!=next.Single||reward.Song.TemplateId!=LocalNormalFiend.Song)
                throw new InvalidDataException("Missing classic raid reward");
            uint target=next.Prey?(next.Single?120u:200u):(next.Single?90u:150u);
            songs=LocalNormalFiend.SongAllowance(assets,history,week,target);
            var prizes=reward.Draw(next.LastRun,dungeon,actor.Id,now);
            if(songs!=0)prizes=prizes.Add(LocalGiftBoxRules.Grant(reward.Song,songs,now));
            string title=Name(next)+(next.Single?"引导":"")+"攻坚成功";
            var delivery=LocalMailboxRules.DeliverClassic(actor,key,new(Name(next),title,"攻坚奖励已发放，请查收。",0,prizes),now);
            if(!delivery.Created)throw new InvalidDataException("Duplicate classic raid reward");
            actor=actor with {Gameplay=actor.Gameplay with {Mailbox=delivery.Next}};
            mail=delivery.MailId;
        }
        string input=JsonSerializer.Serialize(new{RunId=next.LastRun,Dungeon=dungeon,Raid=team,Winner=winner,CharacterId=actor.Id,next.Single,next.Branch});
        string result=JsonSerializer.Serialize(new{next.Phase,next.Finished,Elapsed=elapsed,MailId=mail,SongWeek=week,Songs=songs});
        assets=LocalReceiptAdditions.Append(assets,new(key,input,result));
        if(next.Finished)
        {
            var slot=Weekly(next,now,NextWeeklyOrdinal(next,assets,now));
            assets=LocalReceiptAdditions.Append(assets,new(slot,input,result));
            assets=LocalReceiptAdditions.Append(assets,new(Daily(next,now),input,result));
            if(!next.Single&&reward?.TrophyPool is {} pool)
                assets=pool.Credit(assets,paidEntry,dungeon,next.LastRun,key,now);
        }
        return (actor,assets,mail);
    }
}
