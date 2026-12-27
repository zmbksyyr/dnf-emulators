using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Native per-floor required-item row of etc/towerofgrief.etc's floor dungeon.
/// Mode 1 rows are the paid re-entry invitations after the daily free entries.</summary>
public sealed record LocalGriefTicket(uint Item,uint Count,byte Mode);
public readonly record struct LocalGriefChoice(uint Item,uint Weight,uint Quantity);
public sealed record LocalGriefSlot(string Slot,ImmutableArray<LocalGriefChoice> Choices);
/// <summary>Permanent admission of one Grief tower run. The client's selected tower
/// dungeon is retained separately from the floor dungeon actually started.</summary>
public sealed record LocalGriefEntry(string Policy,ushort Character,Guid Run,uint RequestedDungeon,int Floor,uint Dungeon,long Day,uint Seed,string Hash,uint Ticket);
public sealed record LocalGriefClear(Guid Run,ushort Character,int Floor,uint Dungeon,string Entry,string Death);
public sealed record LocalGriefPlan(LocalGriefEntry Entry,ImmutableArray<LocalAssetDebit> Debits);

/// <summary>Retail Grief tower admission policy. Floor resources and daily/ticket
/// counts come from the read-only PVF; persistent facts are asset receipts.</summary>
public static class LocalGriefRules
{
    public const int Gate=100;
    public const uint FirstDungeon=5115;
    public const int FirstFloor=1;
    public const int TopFloor=100;
    public const int MinimumLevel=90;
    public const int EnterableCount=2;
    public const string Policy="LocalGriefAdmission/v1";
    public static bool Supported(uint id)=>id>=FirstDungeon&&id<(uint)(FirstDungeon+TopFloor);
    public static uint Dungeon(int floor)=>floor is >=FirstFloor and <=TopFloor?FirstDungeon+(uint)(floor-FirstFloor)
        :throw new InvalidDataException("Grief floor is out of range");
    public static int Floor(uint dungeon)=>Supported(dungeon)?(int)(dungeon-FirstDungeon)+FirstFloor
        :throw new InvalidDataException("Grief floor dungeon is out of range");
    public static bool Allowed(LocalCharacter character,uint selected)=>Supported(selected)
        &&character.Gameplay.Initialized&&character.Level>=MinimumLevel;
    public static string EntryKey(Guid run)=>$"grief-entry:{run:N}";
    public static string ClearKey(Guid run)=>$"grief-clear:{run:N}";

    public static LocalGriefEntry ReadEntry(LocalAbaddonHistory history,Guid run)
    {
        string key=EntryKey(run);
        if(!history.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0
            ||receipt.Result!="admitted"||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Grief admission has no permanent receipt");
        var entry=JsonSerializer.Deserialize<LocalGriefEntry>(receipt.Input)??throw new InvalidDataException("Grief admission is absent");
        if(entry.Policy!=Policy||entry.Character!=history.Character||entry.Run!=run||run==Guid.Empty
            ||!Supported(entry.RequestedDungeon)||entry.Floor is <FirstFloor or >TopFloor||entry.Dungeon!=Dungeon(entry.Floor)
            ||entry.Day<20000101||entry.Hash is not {Length:64}||!entry.Hash.All(Uri.IsHexDigit)
            ||receipt.Input!=JsonSerializer.Serialize(entry))
            throw new InvalidDataException("Grief admission identity changed");
        return entry;
    }
    private static LocalAbaddonHistory History(LocalAssetsSnapshot assets)=>new(assets.CharacterId,"",assets.Receipts);
    public static LocalGriefEntry RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var entry=ReadEntry(History(assets),run.RunId);
        if(entry!=run.GriefEntry||entry.Character!=run.CharacterId||entry.Dungeon!=run.Definition?.Id
            ||entry.Floor!=run.Definition?.GriefFloor||entry.Seed!=run.Seed||entry.RequestedDungeon!=run.RequestedDungeon
            ||entry.Hash!=run.Definition?.ResourceHash||assets.Receipts[EntryKey(run.RunId)].Revision>assets.Revision
            ||run.Definition is null||entry.Ticket!=0&&!run.Definition.GriefTickets.Any(t=>t.Mode==1&&t.Item==entry.Ticket))
            throw new InvalidDataException("Grief run differs from its frozen admission");
        return entry;
    }
    public static LocalGriefClear ReadClear(LocalAbaddonHistory history,LocalRewardReceipt receipt)
    {
        var clear=JsonSerializer.Deserialize<LocalGriefClear>(receipt.Input)??throw new InvalidDataException("Grief clear proof is absent");
        if(receipt.Key!=ClearKey(clear.Run)||clear.Run==Guid.Empty||clear.Entry!=EntryKey(clear.Run)
            ||clear.Floor is <FirstFloor or >TopFloor||clear.Dungeon!=Dungeon(clear.Floor)||clear.Character!=history.Character
            ||receipt.Result!=(clear.Death.Length==0?RewardedResult:"floor-cleared")
            ||clear.Death.Length!=0&&!receipt.Grants.IsEmpty||receipt.Input!=JsonSerializer.Serialize(clear))
            throw new InvalidDataException("Grief floor clear identity changed");
        var entry=ReadEntry(history,clear.Run);
        if(entry.Character!=clear.Character||entry.Floor!=clear.Floor||entry.Dungeon!=clear.Dungeon)
            throw new InvalidDataException("Grief floor clear differs from its admission");
        if(!history.Receipts.TryGetValue(clear.Entry,out var admitted)||receipt.Revision<=admitted.Revision)
            throw new InvalidDataException("Grief floor clear precedes its admission");
        if(clear.Death.Length==0)return clear;
        if(!history.Receipts.TryGetValue(clear.Death,out var death)||death.Revision!=receipt.Revision
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input) is not {} source
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result) is not {DungeonCleared:true})
            throw new InvalidDataException("Grief floor clear lacks its terminal death");
        if(source.RunId!=clear.Run||source.Character!=clear.Character||source.Dungeon!=clear.Dungeon||source.ResourceHash!=entry.Hash)
            throw new InvalidDataException("Grief floor clear death belongs to another run");
        return clear;
    }
    // 通关和奖励写在同一条收据里，没有单独的 Boss 死亡收据。
    private const string RewardedResult="floor-rewarded";
    public static LocalRewardReceipt Rewarded(LocalGriefEntry entry)=>new(ClearKey(entry.Run),JsonSerializer.Serialize(
        new LocalGriefClear(entry.Run,entry.Character,entry.Floor,entry.Dungeon,EntryKey(entry.Run),"")),RewardedResult);
    public static int Cleared(LocalAbaddonHistory history)
    {
        var floors=new HashSet<int>();
        foreach(var receipt in history.Receipts.Values.Where(row=>row.Key.StartsWith("grief-clear:",StringComparison.Ordinal)))
        {
            var clear=ReadClear(history,receipt);
            if(!floors.Add(clear.Floor))throw new InvalidDataException("Grief floor was cleared twice");
        }
        int count=0;
        while(count<TopFloor&&floors.Contains(count+1))count++;
        return count;
    }
    public static int NextFloor(LocalAbaddonHistory history)
    {
        int floor=checked(Cleared(history)+1);
        if(floor>TopFloor)throw new InvalidDataException("Grief tower has no floor after its top layer");
        return floor;
    }
    public static long Day(IEnumerable<LocalAbaddonHistory> history,DateTimeOffset now)
    {
        long day=LocalOculusEntryRules.Periods(now).Day;
        foreach(var character in history)
            foreach(var receipt in character.Receipts.Values.Where(row=>row.Key.StartsWith("grief-entry:",StringComparison.Ordinal)))
            {
                var entry=JsonSerializer.Deserialize<LocalGriefEntry>(receipt.Input)??throw new InvalidDataException("Grief admission is absent");
                day=Math.Max(day,ReadEntry(character,entry.Run).Day);
            }
        return day;
    }
    public static int Entries(LocalAbaddonHistory history,long day)
    {
        day=Math.Max(day,history.Receipts.Values.Where(row=>row.Key.StartsWith("grief-entry:",StringComparison.Ordinal))
            .Select(row=>ReadEntry(history,(JsonSerializer.Deserialize<LocalGriefEntry>(row.Input)??throw new InvalidDataException("Grief admission is absent")).Run).Day)
            .DefaultIfEmpty(day).Max());
        return history.Receipts.Values.Where(row=>row.Key.StartsWith("grief-entry:",StringComparison.Ordinal))
            .Select(row=>ReadEntry(history,(JsonSerializer.Deserialize<LocalGriefEntry>(row.Input)??throw new InvalidDataException("Grief admission is absent")).Run))
            .Count(row=>row.Day==day);
    }
    /// <summary>当天已经通关的入场数。没打完就退出、死亡或掉线的入场不占免费次数，否则本层会被邀请函锁住。</summary>
    public static int Spent(LocalAbaddonHistory history,long day)
        =>history.Receipts.Values.Where(row=>row.Key.StartsWith("grief-clear:",StringComparison.Ordinal))
            .Count(row=>ReadEntry(history,ReadClear(history,row).Run).Day==day);
    public static LocalGriefPlan Plan(LocalAssetsSnapshot assets,LocalAbaddonHistory history,LocalCharacter character,Guid run,
        uint requested,uint seed,LocalDungeonDefinition definition,DateTimeOffset now)
    {
        if(run==Guid.Empty||character.Id!=history.Character||assets.CharacterId!=character.Id||!Allowed(character,requested)
            ||definition.GriefFloor is <FirstFloor or >TopFloor||definition.Id!=Dungeon(definition.GriefFloor)
            ||definition.GriefFloor!=NextFloor(history)||definition.GriefTickets.IsDefaultOrEmpty
            ||definition.GriefTickets.Any(t=>t.Mode!=1||t.Count==0||t.Count>ushort.MaxValue))
            throw new InvalidDataException("Grief admission qualification is absent");
        long day=Day([history],now);int spent=Spent(history,day);uint ticket=0;ImmutableArray<LocalAssetDebit> debits=[];
        if(spent>=EnterableCount&&!LocalPlayPolicy.Current.FreeMaterials)
        {
            long seconds=now.ToUnixTimeSeconds();
            foreach(var required in definition.GriefTickets)
            {
                var source=LocalItemRules.All(assets).Where(item=>item.Location==0&&item.Template.TemplateId==required.Item
                        &&item.Count>=required.Count&&!item.Attributes.Locked
                        &&(item.Attributes.ExpiresAt is null||item.Attributes.ExpiresAt>seconds))
                    .OrderBy(item=>item.Slot).FirstOrDefault();
                if(source is null)continue;
                debits=[new(source.InstanceId,required.Count,source)];ticket=required.Item;break;
            }
            if(ticket==0||debits.Length!=1)throw new InvalidDataException("Grief re-entry requires its invitation ticket");
        }
        return new(new(Policy,character.Id,run,requested,definition.GriefFloor,definition.Id,day,seed,definition.ResourceHash,ticket),debits);
    }
    public static LocalAssetsSnapshot AttachClear(LocalAssetsSnapshot assets,LocalDungeonState run,string death)
    {
        var entry=RequireEntry(assets,run);
        var definition=run.Definition??throw new InvalidDataException("Grief definition is absent");
        if(!run.DungeonCleared||definition.GriefFloor is <FirstFloor or >TopFloor
            ||run.Room is not {} room||room.X!=definition.BossX||room.Y!=definition.BossY)
            throw new InvalidDataException("Grief floor clear requires the terminal dungeon clear");
        // The planned snapshot is not materialized yet: its new receipts receive
        // their revision in the shared asset transaction. Content is checked here;
        // ReadClear later requires the materialized terminal revision equality.
        if(!assets.Receipts.TryGetValue(death,out var proof)
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(proof.Input) is not {} source
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(proof.Result) is not {DungeonCleared:true}
            ||source.RunId!=run.RunId||source.Character!=run.CharacterId||source.Dungeon!=definition.Id
            ||source.ResourceHash!=entry.Hash||source.RoomX!=definition.BossX||source.RoomY!=definition.BossY)
            throw new InvalidDataException("Grief floor clear death is not the terminal boss death");
        string key=ClearKey(run.RunId);
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Grief floor clear receipt already exists");
        var clear=new LocalGriefClear(run.RunId,run.CharacterId,definition.GriefFloor,definition.Id,EntryKey(run.RunId),death);
        return LocalReceiptAdditions.Append(assets,new(key,JsonSerializer.Serialize(clear),"floor-cleared"));
    }
}
