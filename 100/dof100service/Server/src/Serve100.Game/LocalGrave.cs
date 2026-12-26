using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Permanent admission of one Grave tower floor. The client selects the
/// single tower dungeon 100002473; the actual floor and its frozen stage monster
/// are derived from the PVF tables and the character's clear receipts.</summary>
public sealed record LocalGraveEntry(string Policy, ushort Character, Guid Run, uint RequestedDungeon, int Floor, uint Dungeon,
    long Period, uint Seed, string Hash, uint Monster, byte Rank);
public sealed record LocalGraveClear(Guid Run, ushort Character, int Floor, uint Dungeon, long Period, string Hash, string Entry, string Death);
public sealed record LocalGravePlan(LocalGraveEntry Entry, ImmutableArray<LocalAssetDebit> Debits);

/// <summary>一次进塔连续挑战，每层使用独立战斗收据。每周六角色共用奖励限额。</summary>
public static partial class LocalGraveRules
{
    public const int Gate=100;
    public const uint Dungeon=100002473;
    public const int MaxStage=100;
    public const int MinimumLevel=100;
    public const int Difficulty=2;
    public const int Seconds=60;
    public const int CharacterLimit=6;
    public const string Policy="LocalGraveAdmission/v1";
    public static bool Supported(uint id)=>id==Dungeon;
    public static bool Allowed(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=MinimumLevel;
    public static string EntryKey(Guid run)=>$"grave-entry:{run:N}";
    public static string ClearKey(Guid run)=>$"grave-clear:{run:N}";

    public static LocalGraveEntry ReadEntry(LocalAbaddonHistory history,Guid run)
    {
        string key=EntryKey(run);
        if(!history.Receipts.TryGetValue(key,out var receipt)||receipt.Key!=key||receipt.Revision<=0
            ||receipt.Result!="admitted"||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("Grave admission has no permanent receipt");
        var entry=JsonSerializer.Deserialize<LocalGraveEntry>(receipt.Input)??throw new InvalidDataException("Grave admission is absent");
        if(entry.Policy!=Policy||entry.Character!=history.Character||entry.Run!=run||run==Guid.Empty
            ||entry.RequestedDungeon!=Dungeon||entry.Dungeon!=Dungeon||entry.Floor is <1 or >MaxStage
            ||entry.Period<=0||entry.Monster<=1||entry.Rank is not (0 or 2 or 3)
            ||entry.Hash is not {Length:64}||!entry.Hash.All(Uri.IsHexDigit)
            ||receipt.Input!=JsonSerializer.Serialize(entry))
            throw new InvalidDataException("Grave admission identity changed");
        return entry;
    }
    private static LocalAbaddonHistory History(LocalAssetsSnapshot assets)=>new(assets.CharacterId,"",assets.Receipts);
    public static LocalGraveEntry RequireEntry(LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        var entry=ReadEntry(History(assets),run.RunId);
        var definition=run.Definition??throw new InvalidDataException("Grave definition is absent");
        var room=definition.Rooms.SingleOrDefault(row=>row.X==definition.BossX&&row.Y==definition.BossY);
        if(entry!=run.GraveEntry||entry.Character!=run.CharacterId||entry.Dungeon!=definition.Id
            ||entry.Floor!=definition.GraveFloor||entry.Seed!=run.Seed||entry.RequestedDungeon!=run.RequestedDungeon
            ||entry.Hash!=definition.ResourceHash||assets.Receipts[EntryKey(run.RunId)].Revision>assets.Revision
            ||definition.Start.X!=definition.BossX||definition.Start.Y!=definition.BossY
            ||room is null||room.Monsters.Length!=1||room.Monsters[0].Code!=entry.Monster||room.Monsters[0].Type!=entry.Rank)
            throw new InvalidDataException("Grave run differs from its frozen admission");
        return entry;
    }
    public static LocalGraveClear ReadClear(LocalAbaddonHistory history,LocalRewardReceipt receipt)
    {
        var clear=JsonSerializer.Deserialize<LocalGraveClear>(receipt.Input)??throw new InvalidDataException("Grave clear proof is absent");
        if(receipt.Key!=ClearKey(clear.Run)||clear.Run==Guid.Empty||clear.Entry!=EntryKey(clear.Run)
            ||clear.Floor is <1 or >MaxStage||clear.Dungeon!=Dungeon||clear.Character!=history.Character
            ||clear.Period<=0||clear.Hash is not {Length:64}||!clear.Hash.All(Uri.IsHexDigit)
            ||receipt.Result!="floor-cleared"||!receipt.Grants.IsEmpty||receipt.Input!=JsonSerializer.Serialize(clear))
            throw new InvalidDataException("Grave floor clear identity changed");
        var entry=ReadEntry(history,clear.Run);
        if(entry.Character!=clear.Character||entry.Floor!=clear.Floor||entry.Dungeon!=clear.Dungeon
            ||entry.Period!=clear.Period||entry.Hash!=clear.Hash)
            throw new InvalidDataException("Grave floor clear differs from its admission");
        if(!history.Receipts.TryGetValue(clear.Entry,out var admitted)||receipt.Revision<=admitted.Revision)
            throw new InvalidDataException("Grave floor clear precedes its admission");
        if(!history.Receipts.TryGetValue(clear.Death,out var death)||death.Revision!=receipt.Revision
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input) is not {} source
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result) is not {DungeonCleared:true})
            throw new InvalidDataException("Grave floor clear lacks its terminal death");
        if(source.RunId!=clear.Run||source.Character!=clear.Character||source.Dungeon!=clear.Dungeon||source.ResourceHash!=entry.Hash)
            throw new InvalidDataException("Grave floor clear death belongs to another run");
        return clear;
    }
    public static int Cleared(LocalAbaddonHistory history,long period)
        =>history.Receipts.Values.Where(r=>r.Key.StartsWith("grave-clear:",StringComparison.Ordinal))
            .Select(r=>ReadClear(history,r)).Where(c=>c.Period==period).Select(c=>c.Floor).DefaultIfEmpty().Max();
    /// <summary>Distinct characters that already hold a Grave admission for the
    /// weekly period. The weekly roster is the 115 reference policy; the PVF
    /// itself has no roster field.</summary>
    public static ImmutableArray<ushort> Roster(IEnumerable<LocalAbaddonHistory> histories,long period)
    {
        var characters=new SortedSet<ushort>();
        foreach(var history in histories)
            foreach(var receipt in history.Receipts.Values.Where(row=>row.Key.StartsWith("grave-entry:",StringComparison.Ordinal)))
            {
                if(!Guid.TryParseExact(receipt.Key["grave-entry:".Length..],"N",out Guid run))
                    throw new InvalidDataException("Grave admission receipt key is invalid");
                var entry=ReadEntry(history,run);
                if(entry.Period==period)characters.Add(history.Character);
            }
        return characters.ToImmutableArray();
    }
    public static bool CanEnter(IEnumerable<LocalAbaddonHistory> histories,ushort character,long period)
    {
        var roster=Roster(histories,period);
        return roster.Contains(character)||roster.Length<CharacterLimit;
    }
    public static LocalGravePlan Plan(LocalAssetsSnapshot assets,ImmutableArray<LocalAbaddonHistory> all,
        LocalAbaddonHistory history,LocalCharacter character,Guid run,uint requested,uint seed,LocalDungeonDefinition definition,DateTimeOffset now)
    {
        long period=LocalOculusEntryRules.Periods(now).Week;
        if(run==Guid.Empty||character.Id!=history.Character||assets.CharacterId!=character.Id||!Allowed(character)
            ||requested!=Dungeon||definition.Id!=Dungeon||definition.GraveFloor is <1 or >MaxStage
            ||definition.Difficulty!=Difficulty
            ||definition.Start.X!=definition.BossX||definition.Start.Y!=definition.BossY
            ||!CanEnter(all,character.Id,period))
            throw new InvalidDataException("Grave admission qualification is absent");
        var room=definition.Rooms.SingleOrDefault(row=>row.X==definition.BossX&&row.Y==definition.BossY)
            ??throw new InvalidDataException("Grave stage room is absent");
        if(room.Monsters.Length!=1||room.Monsters[0] is not {BlocksRoom:true,Dummy:false}||room.Monsters[0].Type is not (0 or 2 or 3))
            throw new InvalidDataException("Grave stage monster is unsupported");
        return new(new(Policy,character.Id,run,requested,definition.GraveFloor,Dungeon,period,seed,
            definition.ResourceHash,room.Monsters[0].Code,room.Monsters[0].Type),[]);
    }
    public static LocalAssetsSnapshot AttachClear(LocalAssetsSnapshot assets,LocalDungeonState run,string death)
    {
        var entry=RequireEntry(assets,run);
        var definition=run.Definition??throw new InvalidDataException("Grave definition is absent");
        if(!run.DungeonCleared||definition.GraveFloor is <1 or >MaxStage
            ||run.Room is not {} room||room.X!=definition.BossX||room.Y!=definition.BossY)
            throw new InvalidDataException("Grave floor clear requires the terminal dungeon clear");
        // The planned snapshot is not materialized yet: its new receipts receive
        // their revision in the shared asset transaction. Content is checked here;
        // ReadClear later requires the materialized terminal revision equality.
        if(!assets.Receipts.TryGetValue(death,out var proof)
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(proof.Input) is not {} source
            ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(proof.Result) is not {DungeonCleared:true}
            ||source.RunId!=run.RunId||source.Character!=run.CharacterId||source.Dungeon!=definition.Id
            ||source.ResourceHash!=entry.Hash||source.RoomX!=definition.BossX||source.RoomY!=definition.BossY)
            throw new InvalidDataException("Grave floor clear death is not the terminal stage death");
        string key=ClearKey(run.RunId);
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Grave floor clear receipt already exists");
        var clear=new LocalGraveClear(run.RunId,run.CharacterId,definition.GraveFloor,definition.Id,entry.Period,entry.Hash,
            EntryKey(run.RunId),death);
        return assets with {Receipts=assets.Receipts.Add(key,new(key,JsonSerializer.Serialize(clear),"floor-cleared"))};
    }
}
