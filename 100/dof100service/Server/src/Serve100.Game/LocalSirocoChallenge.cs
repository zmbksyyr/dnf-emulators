using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSirocoAttempt(ushort Character,long Week,long Day,Guid Id)
{
    public string Key=>$"siroco-attempt:{Week}:{Day}";
    public string ClearKey(uint dungeon)=>$"siroco-clear:{Day}:{dungeon}";
}

// World 194 is a solo sequence in town 40, separate from the attack force on channels 67/68.
public static class LocalSirocoChallenge
{
    public const int Gate=194,Weekly=2,Characters=3,Fame=13284,LimitSeconds=300,Coins=2;
    public const ushort Fatigue=30;
    public const uint First=100000531,Last=100000539;
    public static ImmutableArray<uint> Ids {get;}=[..Enumerable.Range((int)First,9).Select(i=>(uint)i)];
    public static bool Supported(uint id)=>id is >=First and <=Last;

    public static (LocalSirocoAttempt Attempt,ushort Cost) Plan(LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> account,
        uint requested,Guid run,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        var attempt=new LocalSirocoAttempt(assets.CharacterId,period.Week,period.Day,run);
        if(assets.Receipts.TryGetValue(attempt.Key,out var receipt))
        {
            if(!Guid.TryParseExact(receipt.Input,"N",out var id)||id==Guid.Empty||receipt.Result!="admitted")
                throw new InvalidDataException("Invalid Siroco challenge admission");
            attempt=attempt with {Id=id};
            uint next=Ids.FirstOrDefault(stage=>!assets.Receipts.ContainsKey(attempt.ClearKey(stage)));
            if(next==0||next!=requested)throw new InvalidDataException("Siroco challenge cannot skip or repeat a cleared stage");
            return (attempt,0);
        }
        if(requested!=First||run==Guid.Empty)throw new InvalidDataException("Siroco challenge must start at the first gate");
        string prefix=$"siroco-attempt:{period.Week}:";
        bool ThisWeek(string key)=>key.StartsWith(prefix,StringComparison.Ordinal);
        if(assets.Receipts.Keys.Count(ThisWeek)>=Weekly)
            throw new InvalidDataException("Siroco challenge weekly admission limit reached");
        if(!account.Any(row=>row.Character==assets.CharacterId)
            ||account.Count(row=>row.Character!=assets.CharacterId&&row.Receipts.Keys.Any(ThisWeek))>=Characters)
            throw new InvalidDataException("Siroco challenge weekly character limit reached");
        return (attempt,Fatigue);
    }

    public static void RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(run.Gate!=Gate||!Supported(run.Definition?.Id??0)||run.SirocoAttempt is not {} attempt
            ||attempt.Character!=assets.CharacterId||run.CharacterId!=attempt.Character||run.RunId==Guid.Empty
            ||!assets.Receipts.TryGetValue(attempt.Key,out var receipt)||receipt.Input!=attempt.Id.ToString("N")
            ||receipt.Result!="admitted"||receipt.Revision<=0||receipt.Revision>assets.Revision)
            throw new InvalidDataException("Siroco challenge run has no matching admission");
    }

    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long Mail) Complete(LocalCharacter character,
        LocalAssetsSnapshot assets,LocalDungeonState run,string death,DateTimeOffset now)
    {
        RequireEntry(assets,run);
        var attempt=run.SirocoAttempt!;
        uint id=run.Definition!.Id;
        if(!run.DungeonCleared||run.ClearElapsedMilliseconds>=LimitSeconds*1000||!assets.Receipts.ContainsKey(death)
            ||Ids.FirstOrDefault(stage=>!assets.Receipts.ContainsKey(attempt.ClearKey(stage)))!=id)
            throw new InvalidDataException("Siroco stage expired or is not the next uncleared stage");
        string key=attempt.ClearKey(id);
        long mail=0;
        if(id==Last)
        {
            if(run.Definition.SirocoRewards is not {Dungeon:Last} rewards)
                throw new InvalidDataException("Missing Siroco challenge rewards");
            var delivery=LocalMailboxRules.DeliverSiroco(character.Id,character.Gameplay.Mailbox,key,rewards,run.RunId,now);
            if(!delivery.Created)throw new InvalidDataException("Duplicate Siroco challenge reward");
            mail=delivery.MailId;
            character=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
        }
        return (character,assets with {Receipts=assets.Receipts.Add(key,new(key,run.RunId.ToString("N"),death))},mail);
    }

    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        RequireEntry(assets,run);
        if(!run.Current(account)||!assets.Current(account)||!run.DungeonCleared||run.Death is not null
            ||run.Phase!=LocalDungeonPhase.Ready||run.Room is not {} room
            ||room.X!=run.Definition!.BossX||room.Y!=run.Definition.BossY||!LocalDungeonCombatRules.RoomCleared(run,room)
            ||!assets.Receipts.TryGetValue(run.SirocoAttempt!.ClearKey(run.Definition.Id),out var clear)
            ||clear.Input!=run.RunId.ToString("N")||!assets.Receipts.ContainsKey(clear.Result))
            throw new InvalidDataException("Missing Siroco challenge stage clear");
        ushort actor=LocalDungeonNavigation.ActorBase(run);
        if(!LocalDungeonCombatRules.ReadCommittedDeath(account,assets,run,room,actor).DungeonCleared)
            throw new InvalidDataException("Missing committed Siroco boss death");
        return actor;
    }
}
