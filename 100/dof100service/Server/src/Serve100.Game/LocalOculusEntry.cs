using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public readonly record struct LocalOculusPeriods(long Day,long Week);
public readonly record struct LocalOculusEntryCounts(long Day,long Week,byte DailyUsed,byte WeeklyUsed);
public sealed record LocalOculusEntryReceipt(string Policy,Guid Owner,long Epoch,ushort CharacterId,long SelectionGeneration,
    Guid RunId,ushort Mode,uint Dungeon,string ModeHash,string DungeonHash,byte Maze,uint Seed,ushort ActorFirst,
    byte StartX,byte StartY,uint StartMap,DateTimeOffset EnteredAt,long Day,long Week,
    byte DailyOrdinal,byte WeeklyOrdinal,byte DailyLimit,byte WeeklyLimit,ushort FatigueCost,ushort FatigueBefore,ushort FatigueAfter);
public sealed record LocalOculusEntryPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalOculusEntryReceipt Receipt,
    LocalOculusEntryCounts Counts);

/// <summary>Adopted official shared-entry policy with the current PVF limits.
/// Run/day/week proofs and fatigue are planned for one existing asset transaction.</summary>
public static class LocalOculusEntryRules
{
    public const string Policy="OfficialSharedOculusEntryCnSchedule/v1";
    private const string RunPrefix="oculus-entry:run:";
    private const string DayPrefix="oculus-entry:day:100000007:";
    private const string WeekPrefix="oculus-entry:week:100000007:";
    private const string Result="admitted";
    public static string RunKey(Guid run)=>RunPrefix+run.ToString("N");
    private static string DayKey(long day,byte ordinal)=>DayPrefix+day.ToString(CultureInfo.InvariantCulture)+":"+ordinal.ToString(CultureInfo.InvariantCulture);
    private static string WeekKey(long week,byte ordinal)=>WeekPrefix+week.ToString(CultureInfo.InvariantCulture)+":"+ordinal.ToString(CultureInfo.InvariantCulture);

    public static LocalOculusPeriods Periods(DateTimeOffset now)
    {
        if(now.Year is <2000 or >9998)throw new InvalidDataException("Oculus period clock is outside the supported calendar");
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        var date=DateOnly.FromDateTime(local.DateTime);
        var thursday=date.AddDays(-((7+(int)date.DayOfWeek-(int)DayOfWeek.Thursday)%7));
        static long Key(DateOnly value)=>long.Parse(value.ToString("yyyyMMdd",CultureInfo.InvariantCulture),CultureInfo.InvariantCulture);
        return new(Key(date),Key(thursday));
    }

    public static LocalOculusEntryCounts Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var entries=Entries(assets);var period=Periods(now);
        long day=Math.Max(period.Day,entries.IsEmpty?0:entries.Max(entry=>entry.Day));
        long week=Math.Max(period.Week,entries.IsEmpty?0:entries.Max(entry=>entry.Week));
        return new(day,week,checked((byte)entries.Count(entry=>entry.Day==day)),checked((byte)entries.Count(entry=>entry.Week==week)));
    }

    public static LocalOculusEntryPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(assets,account);
        var character=account.Selected!;
        if(party.Owner!=account.OwnerGuid||party.Epoch!=account.Epoch||party.CharacterId!=character.Id
            ||party.SelectionGeneration<=0||party.PartyId==Guid.Empty||party.Phase!=LocalOculusPhase.Starting
            ||party.Mode!=mode.Mode||party.SourceHash!=mode.SourceHash
            ||party.Members.IsDefaultOrEmpty||party.Members.Length<mode.Rules.MinimumMembers
            ||party.Members.Distinct().Count()!=party.Members.Length||!party.Members.Contains(character.Id)
            ||run.Owner!=account.OwnerGuid||run.Epoch!=account.Epoch||run.CharacterId!=character.Id
            ||run.RunId!=party.PartyId||run.Phase!=LocalDungeonPhase.Loading||run.Definition!=mode.Dungeon
            ||run.Room!=mode.Dungeon.Start||run.ActorFirst<402||!LocalOculusLobbyRules.Eligible(character)
            ||mode.Rules.NeedFatigue==0||mode.Rules.DailyEntryLimit is <1 or >127||mode.Rules.WeeklyEntryLimit is <1 or >127
            ||assets.Receipts.ContainsKey(RunKey(run.RunId)))
            throw new InvalidDataException("Oculus entry lacks its unchanged armed party, prepared dungeon or fresh run identity");
        var counts=Read(assets,now);
        if(counts.DailyUsed>=mode.Rules.DailyEntryLimit||counts.WeeklyUsed>=mode.Rules.WeeklyEntryLimit)
            throw new InvalidDataException("Oculus shared daily or weekly entry limit is exhausted");
        var progression=LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,now);
        if(progression.Hp==0||progression.Fatigue<mode.Rules.NeedFatigue)
            throw new InvalidDataException("Insufficient fatigue or living player for Oculus entry");
        ushort remaining=checked((ushort)(progression.Fatigue-mode.Rules.NeedFatigue));
        var nextCharacter=character with {Gameplay=character.Gameplay with {Progression=progression with {Fatigue=remaining}}};
        var receipt=new LocalOculusEntryReceipt(Policy,account.OwnerGuid,account.Epoch,character.Id,party.SelectionGeneration,
            run.RunId,mode.Mode,mode.Dungeon.Id,mode.SourceHash,mode.Dungeon.ResourceHash,mode.Dungeon.MazeIndex,run.Seed,run.ActorFirst,
            run.Room.X,run.Room.Y,run.Room.MapId,now.ToUniversalTime(),counts.Day,counts.Week,
            checked((byte)(counts.DailyUsed+1)),checked((byte)(counts.WeeklyUsed+1)),
            checked((byte)mode.Rules.DailyEntryLimit),checked((byte)mode.Rules.WeeklyEntryLimit),
            mode.Rules.NeedFatigue,progression.Fatigue,remaining);
        string input=JsonSerializer.Serialize(receipt);
        var next=LocalAssetMutations.PlanChange(account,assets,[],[],new(),new(RunKey(run.RunId),input,Result));
        next=next with {Receipts=next.Receipts.Add(DayKey(receipt.Day,receipt.DailyOrdinal),new(DayKey(receipt.Day,receipt.DailyOrdinal),input,Result))
            .Add(WeekKey(receipt.Week,receipt.WeeklyOrdinal),new(WeekKey(receipt.Week,receipt.WeeklyOrdinal),input,Result))};
        return new(nextCharacter,next,receipt,new(counts.Day,counts.Week,receipt.DailyOrdinal,receipt.WeeklyOrdinal));
    }

    public static LocalOculusEntryReceipt ValidateRun(LocalAssetsSnapshot assets,LocalAccountSnapshot account,
        LocalOculusState party,LocalOculusModeDefinition mode,LocalDungeonState run)
    {
        var source=Entries(assets).SingleOrDefault(entry=>entry.RunId==run.RunId)
            ??throw new InvalidDataException("Oculus run has no jointly committed entry proof");
        if(source.Owner!=account.OwnerGuid||source.Epoch!=account.Epoch||source.CharacterId!=account.Selected?.Id
            ||source.SelectionGeneration!=party.SelectionGeneration||source.RunId!=party.PartyId||source.Mode!=party.Mode
            ||source.Dungeon!=mode.Dungeon.Id||source.ModeHash!=party.SourceHash||source.ModeHash!=mode.SourceHash
            ||run.Definition!=mode.Dungeon||source.DungeonHash!=run.Definition.ResourceHash||source.Maze!=run.Definition.MazeIndex
            ||source.Seed!=run.Seed||source.ActorFirst!=run.ActorFirst||source.StartX!=run.Definition.Start.X
            ||source.StartY!=run.Definition.Start.Y||source.StartMap!=run.Definition.Start.MapId)
            throw new InvalidDataException("Oculus run differs from its complete committed admission");
        return source;
    }

    private static ImmutableArray<LocalOculusEntryReceipt> Entries(LocalAssetsSnapshot assets)
    {
        var result=ImmutableArray.CreateBuilder<LocalOculusEntryReceipt>();
        var markers=new HashSet<string>(StringComparer.Ordinal);
        var days=new Dictionary<long,byte>();var weeks=new Dictionary<long,byte>();
        long latestDay=0,latestWeek=0,revision=0;
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(RunPrefix,StringComparison.Ordinal)).OrderBy(pair=>pair.Value.Revision))
        {
            LocalOculusEntryReceipt entry;
            try{entry=JsonSerializer.Deserialize<LocalOculusEntryReceipt>(pair.Value.Input)
                ??throw new InvalidDataException("Oculus entry receipt is absent");}
            catch(JsonException error){throw new InvalidDataException("Oculus entry receipt is malformed",error);}
            var observed=Periods(entry.EnteredAt);
            uint dungeon=entry.Mode switch {0=>LocalOculusRewardRules.Normal,2=>LocalOculusRewardRules.Guide,6=>LocalOculusRewardRules.Single,_=>0};
            if(entry.Policy!=Policy||entry.Owner==Guid.Empty||entry.Epoch<=0||entry.CharacterId!=assets.CharacterId
                ||entry.SelectionGeneration<=0||entry.RunId==Guid.Empty||dungeon==0||entry.Dungeon!=dungeon
                ||!Hash(entry.ModeHash)||!Hash(entry.DungeonHash)||entry.ActorFirst<402||entry.StartX>=5||entry.StartY>=3||entry.StartMap==0
                ||entry.EnteredAt.Offset!=TimeSpan.Zero||observed.Day<20000101||observed.Week<19991230
                ||entry.Day!=Math.Max(latestDay,observed.Day)||entry.Week!=Math.Max(latestWeek,observed.Week)
                ||entry.DailyLimit is <1 or >127||entry.WeeklyLimit is <1 or >127
                ||entry.DailyOrdinal!=days.GetValueOrDefault(entry.Day)+1||entry.DailyOrdinal>entry.DailyLimit
                ||entry.WeeklyOrdinal!=weeks.GetValueOrDefault(entry.Week)+1||entry.WeeklyOrdinal>entry.WeeklyLimit
                ||entry.FatigueCost==0||entry.FatigueBefore<entry.FatigueCost||entry.FatigueAfter!=entry.FatigueBefore-entry.FatigueCost
                ||pair.Key!=RunKey(entry.RunId)||pair.Value.Key!=pair.Key||pair.Value.Result!=Result
                ||pair.Value.Revision<=revision||pair.Value.Revision>assets.Revision||!pair.Value.Grants.IsEmpty
                ||JsonSerializer.Serialize(entry)!=pair.Value.Input)
                throw new InvalidDataException("Oculus entry receipt conflicts with its frozen source or contiguous limits");
            foreach(string key in new[]{DayKey(entry.Day,entry.DailyOrdinal),WeekKey(entry.Week,entry.WeeklyOrdinal)})
                if(!markers.Add(key)||!assets.Receipts.TryGetValue(key,out var marker)
                    ||!LocalItemRules.SameReceipt(pair.Value with {Key=key},marker))
                    throw new InvalidDataException("Oculus entry lacks its jointly committed daily and weekly markers");
            latestDay=entry.Day;latestWeek=entry.Week;revision=pair.Value.Revision;
            days[entry.Day]=entry.DailyOrdinal;weeks[entry.Week]=entry.WeeklyOrdinal;result.Add(entry);
        }
        if(assets.Receipts.Keys.Any(key=>(key.StartsWith(DayPrefix,StringComparison.Ordinal)||key.StartsWith(WeekPrefix,StringComparison.Ordinal))&&!markers.Contains(key)))
            throw new InvalidDataException("Oculus entry counter has no complete run source");
        return result.ToImmutable();
    }
    private static bool Hash(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
