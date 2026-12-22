using System.Text.Json;

namespace Serve100.Game;

public readonly record struct LocalLostLandCount(bool Free,bool Ticket)
{
    public byte Remaining=>(byte)((Free?1:0)+(Ticket?1:0));
}

// One free visit per character and business day, plus one outstanding
// extra visit. Consuming the extra permits another ticket that same day.
public static class LocalLostLandAdmission
{
    private const string Prefix="lost-land:v1:";
    private static string Key(Guid id)=>Prefix+id.ToString("N");
    private static DateOnly Day(DateTimeOffset time)=>
        DateOnly.FromDateTime(time.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6));
    private sealed record Fact(Guid Operation,Guid Owner,long Epoch,ushort Character,DateTimeOffset At,
        uint Tower,uint Ticket,Guid Instance,ushort Slot);
    private static LocalLostLandCount Step(LocalLostLandCount before,Fact fact)
    {
        if(fact.Ticket!=0)
        {
            if(fact.Ticket is not (10093452 or 10147358)||fact.Instance==Guid.Empty||fact.Tower!=0||before.Ticket)
                throw new InvalidDataException("Lost Land ticket cannot be stacked or lacks a source");
            return before with {Ticket=true};
        }
        if(fact.Tower is <11247 or >11249||fact.Instance!=Guid.Empty||fact.Slot!=0||before.Remaining==0)
            throw new InvalidDataException("Lost Land requires an available visit and one tower");
        return before.Free?before with {Free=false}:before with {Ticket=false};
    }

    private static string Result(LocalLostLandCount count)=>JsonSerializer.Serialize(count);

    private static Fact Parse(string input)
    {
        try{return JsonSerializer.Deserialize<Fact>(input)??throw new InvalidDataException("Lost Land fact absent");}
        catch(JsonException ex){throw new InvalidDataException("Lost Land fact malformed",ex);}
    }

    public static LocalLostLandCount Read(LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        var count=new LocalLostLandCount(true,false);
        DateOnly last=default;
        long revision=0;
        foreach(var pair in assets.Receipts.Where(pair=>pair.Key.StartsWith(Prefix,StringComparison.Ordinal))
            .OrderBy(pair=>pair.Value.Revision))
        {
            var receipt=pair.Value;
            var fact=Parse(receipt.Input);
            DateOnly day=Day(fact.At);
            if(day<last||fact.Character!=assets.CharacterId||fact.Owner==Guid.Empty||fact.Epoch<=0||fact.Operation==Guid.Empty
                ||pair.Key!=Key(fact.Operation)||receipt.Key!=pair.Key||receipt.Revision<=revision||receipt.Revision>assets.Revision
                ||!receipt.Grants.IsEmpty||receipt.Input!=JsonSerializer.Serialize(fact))
                throw new InvalidDataException("Lost Land receipt differs from its character or business day");
            if(day!=last)count=new(true,false);
            count=Step(count,fact);
            if(receipt.Result!=Result(count))throw new InvalidDataException("Lost Land count differs from its history");
            last=day;revision=receipt.Revision;
        }
        if(last>Day(now))throw new InvalidDataException("Lost Land day moved backwards");
        return last==Day(now)?count:new(true,false);
    }

    private static LocalLostLandCount Require(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        Guid operation,DateTimeOffset now)
    {
        LocalAssetsRules.Validate(assets,account);
        if(operation==Guid.Empty||assets.Receipts.ContainsKey(Key(operation))||account.OwnerGuid==Guid.Empty
            ||account.Epoch<=0||account.Phase!=LocalEntryPhase.TownReady||account.Selected is not {Level:>=25})
            throw new InvalidDataException("Lost Land requires a fresh operation for a level 25 town character");
        return Read(assets,now);
    }

    private static LocalRewardReceipt Receipt(LocalLostLandCount count,Fact fact)
        =>new(Key(fact.Operation),JsonSerializer.Serialize(fact),Result(Step(count,fact)));

    // Called after the town item command's session and cooldown checks.
    public static LocalAssetsSnapshot PlanTicket(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        Guid operation,DateTimeOffset now,ushort slot,Guid instance)
    {
        var count=Require(account,assets,operation,now);
        var row=assets.Items.SingleOrDefault(item=>item.InstanceId==instance&&item.Location==0&&item.Slot==slot);
        if(row is null||row.Template.Kind!=LocalItemKind.Stackable||row.Attributes.Locked)
            throw new InvalidDataException("Lost Land ticket slot is not available");
        var fact=new Fact(operation,account.OwnerGuid,account.Epoch,assets.CharacterId,now,0,row.Template.TemplateId,instance,slot);
        return LocalAssetMutations.PlanChange(account,assets,[new(instance,1,row)],[],new(),Receipt(count,fact));
    }

    // Only the session owner supplies the run ID, solo state and RNG. Keep
    // this pending receipt through retries; never re-roll at room load.
    public static LocalAssetsSnapshot PlanEntry(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        Guid runId,DateTimeOffset now,LocalChannelState channel,bool soloAndIdle,Random? random=null)
    {
        var count=Require(account,assets,runId,now);
        if(channel is not {Ready:true,Kind:LocalChannelKind.Town}||!soloAndIdle||count.Remaining==0
            ||account.Selected is not {Town:40,Area:0,Gameplay.Progression.Hp:>0})
            throw new InvalidDataException("Lost Land requires Joann's camp and an idle solo character");
        uint tower=checked((uint)(random??Random.Shared).Next(11247,11250));
        var fact=new Fact(runId,account.OwnerGuid,account.Epoch,assets.CharacterId,now,tower,0,Guid.Empty,0);
        return LocalAssetMutations.PlanChange(account,assets,[],[],new(),Receipt(count,fact));
    }

    // Only install once, from the just-committed admission, never on a
    // C37 replay. The persisted owner fence also excludes prior sessions.
    public static LocalLostLandRun Open(LocalAccountSnapshot account,LocalAssetsSnapshot committed,Guid runId,
        TimeProvider? clock=null)
    {
        if(!committed.Current(account)||account.Phase!=LocalEntryPhase.TownReady
            ||!committed.Receipts.TryGetValue(Key(runId),out var receipt)||receipt.Revision<=0
            ||receipt.Revision!=committed.Revision)throw new InvalidDataException("Lost Land admission not committed");
        var fact=Parse(receipt.Input);
        if(fact.Ticket!=0||fact.Owner!=account.OwnerGuid||fact.Epoch!=account.Epoch)
            throw new InvalidDataException("Lost Land entry belongs to another session");
        _=Read(committed,fact.At);
        return new(account,runId,fact.Tower,clock??TimeProvider.System);
    }
}
