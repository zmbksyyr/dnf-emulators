using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

public readonly record struct LocalEpicInput(uint Template,ushort Slot,uint Count);
public sealed record LocalEpicOption(ushort Slot,byte Group,byte Choice);
public sealed record LocalEpicProductionCommand(ushort Opcode,ushort Sequence,uint Target,ImmutableArray<LocalEpicInput> Inputs):SessionCommand
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalEpicOption? Option {get;init;}
}
public sealed record LocalEpicMachine(string Week,int Used=0,int Target=0,int Charge=0,int SinceBig=0,int SpecialMade=0);
public sealed record LocalEpicProductionReply(LocalEpicMachine State,int Value,bool Bonus=false);

// FreshRoot EpicProductionCN, CN100. Keep the machine and both quest counters in
// the same character transaction as the exact slots spent and the output grant.
public static partial class LocalEpicProduction
{
    public const int MaxPoints=1380000;
    private const string Prefix="epic-production:v1:";
    private const string OptionPrefix="epic-ability:v1:";
    private const int Weekly=7;
    private static IEnumerable<LocalRewardReceipt> History(LocalAssetsSnapshot assets,string prefix=Prefix)=>
        assets.Receipts.Values.Where(r=>r.Key.StartsWith(prefix,StringComparison.Ordinal)).OrderByDescending(r=>r.Revision);

    public static LocalEpicMachine? Read(LocalCharacter c,LocalAssetsSnapshot assets,DateTimeOffset now)
    {
        if(History(assets).FirstOrDefault() is not {} last)return null;
        LocalEpicMachine? state;
        try{state=JsonSerializer.Deserialize<LocalEpicMachine>(last.Result);}
        catch(JsonException ex){throw new InvalidDataException("Invalid epic machine record",ex);}
        if(state is null||state.Week is not {Length:8}||state.Used is <0 or >Weekly||state.Charge is <0 or >=MaxPoints
            ||state.SinceBig is <0 or >9||state.SpecialMade<0
            ||(state.Target==0?state.Charge!=0:!Selectable(c.Job,state.Target)))
            throw new InvalidDataException("Invalid epic machine counters");
        string week=LocalFateRules.WeekKey(now);
        return string.CompareOrdinal(week,state.Week)>0?state with {Week=week,Used=0}:state;
    }

    private static int Gain(byte level,int made,ImmutableArray<LocalEpicInput> inputs)
    {
        int groups=0,points=0;
        foreach(var part in inputs)
        {
            var (group,amount)=part.Template switch
            {
                10163130=>(1,1000),
                10163131 when level>=75=>(2,2000),
                10163132 when level>=85=>(4,7000),
                10163133 when level>=86=>(4,10000+1000*Math.Min(5,Math.Max(0,made-1)/20)),
                10163134 when level>=86=>(4,20000),
                _=>(0,0)
            };
            if(amount==0||(groups&group)!=0||part.Count!=1)throw new InvalidDataException("Invalid or duplicate catalyst grade");
            groups|=group;points+=amount;
        }
        return points;
    }

    private static uint Produce(byte level,uint liquid,ImmutableArray<LocalEpicInput> rows,LocalItemTemplate first,
        Func<LocalItemTemplate,bool>? catalystWeapon,Action<uint> spendOne)
    {
        switch(liquid)
        {
            case 10163130:
                int total=0,smallest=int.MaxValue;
                foreach(var row in rows)
                {
                    int weight=Points(row.Template);
                    if(weight<=0||row.Count>750)throw new InvalidDataException("Invalid ordinary catalyst material");
                    total+=weight*(int)row.Count;smallest=Math.Min(smallest,weight);
                }
                if(total>=75000&&total-smallest<75000)return 1;
                break;
            case 10163131 when level>=75:
                if(rows.All(x=>x.Template is 3137 or 3141 or 3146 or 3150 or 3155 or 3160 && x.Count<=50)
                    &&rows.Sum(x=>x.Count)==50)return 1;
                break;
            case 10163132 when level>=85&&rows is [{Count:1}]&&catalystWeapon?.Invoke(first)==true:
                spendOne(10099774);return Random.Shared.Next(100)<30?4u:3u;
            case 10163133 when level>=86&&rows is [{Count:1}]&&Special(first.TemplateId):return 1;
            case 10163134 when level>=86&&rows is [{Template:10163136,Count:1}]:
                spendOne(10099775);return 1;
        }
        throw new InvalidDataException("Catalyst recipe or material quantity mismatch");
    }

    internal static async ValueTask<CommandEffect> ExecuteAsync(LocalEpicProductionCommand command,CommandContext context,
        ILocalAssetsStore store,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?> items,Func<LocalItemTemplate,bool>? catalystWeapon,
        DateTimeOffset now,CancellationToken token)
    {
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason,LocalGameplayStatus status=LocalGameplayStatus.Rejected)=>
            new("LocalEpicProduction",new LocalGameplayOutcome(status,account,context.Snapshot.Get<LocalAssetsSnapshot>(),Reason:reason,Error:3));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Lease lost",LocalGameplayStatus.LeaseLost);
        if(account.Selected is not {Level:>=55,Gameplay.Initialized:true} c
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Reject("Production requires a ready town and level 55");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(before,account);
            var rows=command.Inputs;
            if(rows.IsDefault||rows.Length>64||rows.Any(x=>x.Count==0)||rows.DistinctBy(x=>x.Slot).Count()!=rows.Length)
                return Reject("Invalid material list");
            // Sequence numbers can wrap. Only recent identical frames in this login are replays.
            string input=JsonSerializer.Serialize(new {account.OwnerGuid,account.Epoch,command});
            if(History(before,command.Opcode==1413?OptionPrefix:Prefix).Take(32).Any(r=>r.Input==input))
                return Reject("Repeated production request");
            if((command.Opcode==1413)!=(command.Option is not null))return Reject("Invalid production ability fields");
            var m=Read(c,before,now)??new LocalEpicMachine(LocalFateRules.WeekKey(now));
            if(command.Opcode==1413)
            {
                var plan=PlanOption(account,before,command,now);
                return await Commit(plan.Assets,new(m,command.Option!.Choice));
            }
            var bag=LocalItemRules.All(before).Where(i=>i.Location==0).OrderBy(i=>i.Slot).ToArray();
            var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
            void SpendOne(uint id)
            {
                var row=bag.FirstOrDefault(i=>i.Template.TemplateId==id&&!i.Attributes.Locked
                    &&(i.Attributes.ExpiresAt is not {} end||end>now.ToUnixTimeSeconds())
                    &&debits.All(d=>d.InstanceId!=i.InstanceId))??throw new InvalidDataException("Required carbon or soul is missing");
                debits.Add(new(row.InstanceId,1,row));
            }
            if(command.Opcode==1410)rows=ReplacementCost(rows);
            foreach(var part in rows)
            {
                var row=bag.SingleOrDefault(i=>i.Slot==part.Slot&&i.Template.TemplateId==part.Template);
                if(row is null||row.Count<part.Count)return Reject("Material slot or quantity changed");
                debits.Add(new(row.InstanceId,part.Count,row));
            }
            uint output=0,quantity=0;
            bool bonus=false;
            int value;
            switch(command.Opcode)
            {
                case 1409 when rows.IsEmpty&&m.Target==0&&Selectable(c.Job,checked((int)command.Target)):
                    value=(int)command.Target;m=m with {Target=value};break;
                case 1410 when m.Target!=0&&m.Target!=command.Target&&Selectable(c.Job,checked((int)command.Target)):
                    value=(int)command.Target;m=m with {Target=value};break;
                case 1412 when rows.Length>0:
                    output=command.Target;
                    quantity=Produce(c.Level,output,rows,debits[0].Expected!.Template,catalystWeapon,SpendOne);
                    if(output==10163133)m=m with {SpecialMade=checked(m.SpecialMade+1)};
                    value=(int)quantity;break;
                case 1411 when command.Target==0&&rows.Length is >=1 and <=3&&m.Target!=0&&m.Used<Weekly:
                    int points=Gain(c.Level,m.SpecialMade,rows);
                    SpendOne(10163135);
                    int run=m.SinceBig+1;
                    bonus=run>=10||run>=6&&Random.Shared.Next(100)<8;
                    value=Math.Min(MaxPoints,m.Charge+points*(bonus?2:1));
                    m=m with {Charge=value,Used=m.Used+1,SinceBig=bonus?0:run};
                    if(value==MaxPoints)
                    {output=(uint)m.Target;quantity=1;m=m with {Target=0,Charge=0,SinceBig=0};}
                    foreach(ushort id in new ushort[]{10024,10026})
                    {
                        if(!c.Gameplay.Quests.Active.TryGetValue(id,out var active)||active.GmReady
                            ||quests.Get(id) is not {Kind:LocalQuestKind.EpicProduction} quest
                            ||LocalQuestsRules.AcceptanceIssue(c,quest,quests) is not null)continue;
                        LocalQuestsRules.ValidateActive(quest,active);
                        if(active.Remaining[0]!=0)c=LocalQuestsRules.Set(c,id,active with
                            {Remaining=[0],Receipts=active.Receipts.Add("epic-production:processed")});
                    }
                    break;
                default:return Reject("Invalid production operation, weapon or weekly limit");
            }
            ImmutableArray<LocalAssetGrant> grants=output==0?[]:
                [LocalGiftBoxRules.Grant(items(output)??throw new InvalidDataException("Production output unavailable"),quantity,now) with {Detail=[]}];
            var receipt=new LocalRewardReceipt(Prefix+checked(before.Revision+1),input,JsonSerializer.Serialize(m));
            var next=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),grants,new(),receipt,c);
            return await Commit(next,new(m,value,bonus));

            async ValueTask<CommandEffect> Commit(LocalAssetsSnapshot planned,LocalEpicProductionReply reply)
            {
                var write=await store.PrepareGameplayChangeAsync(account,before,c,planned,token);
                try{return new("LocalEpicProduction",Prepared:new LocalGameplayPrepared(write,account,before,c,planned,
                    (a,b)=>new LocalGameplayOutcome(LocalGameplayStatus.Progressed,a,b,Apply:true){Production=reply}));}
                catch{write.Dispose();throw;}
            }
        }
        catch(LocalEntryLeaseException){return Reject("Lease lost",LocalGameplayStatus.LeaseLost);}
        catch(LocalEntryPersistenceException ex){return Reject(ex.Phase,LocalGameplayStatus.PersistenceFailure);}
        catch(InvalidDataException ex){return Reject(ex.Message);}
        catch(OverflowException){return Reject("Production value exceeds native range");}
    }
}
