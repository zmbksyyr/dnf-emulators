using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    // 角色自己的城镇恢复余额。存剩余秒数，不写离线到期时间。
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalTownWeakness? Weakness {get;init;}
}

public sealed record LocalTownWeakness(Guid Id,int Seconds)
{
    public const int Duration=600;
    public static LocalTownWeakness Begin()=>new(Guid.NewGuid(),Duration);
    public byte Condition=>checked((byte)(100-(Seconds*(100-LocalRevivalRules.DeathWeaknessCondition)+Duration-1)/Duration));
}

public sealed record LocalStaminaCommand(ushort? Mode=null):SessionCommand;
public sealed record LocalStaminaClock(Guid Owner,long Epoch,ushort Actor,Guid Weakness,long From):IModuleState
{
    public static LocalStaminaClock Empty {get;}=new(Guid.Empty,0,0,Guid.Empty,0);
}
public sealed record LocalStaminaOutcome(ushort Error,LocalStaminaClock? Clock=null,LocalAccountSnapshot? Account=null,
    LocalAssetsSnapshot? Assets=null):IModuleOutcome
{
    public string Status=>Error==0?"Recovered":"NotRecovered";
    public ImmutableArray<IModuleState> StateChanges=>Clock is null?[]:Account!=null&&Assets!=null?[Account,Assets,Clock]:[Clock];
}
public sealed record LocalStaminaPlan(DateTimeOffset At,LocalCharacter Character,LocalAssetsSnapshot Assets,bool Contract);

public static class LocalTownStamina
{
    public const byte DailyLimit=10;
    // etc/(r)serverparameter.etc [stamina recovery cost]，第 1 行为 Lv1。04ADACDC 的普通酒馆价。
    private static ReadOnlySpan<int> FullCost=>
    [
        0,0,0,0,0,0,0,0,0,0,
        0,0,0,0,0,0,0,0,0,5000,
        5210,5420,5630,5840,6050,6260,6470,6680,6890,7100,
        7310,7680,8065,8465,8880,9310,9760,10230,10720,11230,
        11760,12310,12880,13470,14080,14710,15370,16060,16780,17530,
        18310,19120,19960,20830,21730,22670,23650,24670,25730,26830,
        27970,29150,30370,31630,32930,34270,35650,37070,38530,40030,
        41480,42880,44230,45530,46780,47980,49130,50230,51280,52280,
        53230,54130,54980,55780,56530,57230,57880,58480,59030,59530,
        59980,60380,60730,61030,61280,61480,61630,61730,61780
    ];
    public static int Price(byte level,byte condition)
    {
        if(level is <6 or >100||condition is <10 or >=100)throw new InvalidDataException("Invalid town recovery price input");
        return FullCost[Math.Min((int)level,FullCost.Length)-1]*(100-condition)/90;
    }

    private static LocalStaminaPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,bool contract,DateTimeOffset at)
    {
        if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay:{Initialized:true,Weakness:{} debt}} actor}
            ||debt.Seconds is <=0 or >LocalTownWeakness.Duration||debt.Id==Guid.Empty)
            throw new InvalidDataException("No active town weakness");
        // 以已存并通过 N33/N4 同步的体力计费，契约与金币二选一。
        int price=contract?0:Price(actor.Level,debt.Condition);
        if(before.Gold<price)return null;
        var usage=contract?LocalCharacterServiceRules.Consume(account,actor,LocalFreeStaminaService.Slot,DailyLimit,at)
            :actor.Gameplay.CharacterServices;
        var next=actor with {Gameplay=actor.Gameplay with {Weakness=null,CharacterServices=usage}};
        return new(at,next,before with {Gold=before.Gold-price},contract);
    }

    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalStaminaPlan plan)
    {
        var expected=Plan(account,before,plan.Contract,plan.At);
        if(expected is null||!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character}))
            throw new InvalidDataException("Stamina payment or character state mismatch");
        LocalAssetsRules.ValidateGameplayPlan(account,before,LocalCharacterServiceRules.RestoreUsage(plan.Character,account.Selected!),plan.Assets);
    }

    public static bool InTown(SessionSnapshot snapshot,LocalAccountSnapshot account)=>
        account is {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Initialized:true}}
        &&snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
        &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
        &&!LocalSkillBuilds.IsDuel(snapshot.Get<LocalChannelState>())
        &&snapshot.Get<LocalFateState>()?.Current(account)!=true;

    internal static async ValueTask<CommandEffect> Execute(ILocalAssetsStore store,CommandContext context,
        LocalStaminaCommand command,TimeProvider time,CancellationToken token)
    {
        var snapshot=context.Snapshot;
        var account=snapshot.Get<LocalAccountSnapshot>();
        var prior=snapshot.Get<LocalStaminaClock>();
        bool tick=command.Mode==null;
        static CommandEffect Reply(ushort error,LocalStaminaClock? clock=null)=>
            new("LocalStamina",new LocalStaminaOutcome(error,clock));
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId)||!InTown(snapshot,account)
            ||account.Selected is not {} actor||command.Mode>1)
            return Reply(18,tick&&prior is {Actor:>0}?LocalStaminaClock.Empty:null);
        if(actor.Gameplay.Weakness is not {} weak)return Reply(19,LocalStaminaClock.Empty);
        if(weak.Seconds is <=0 or >LocalTownWeakness.Duration||weak.Id==Guid.Empty)return Reply(18);
        long now=time.GetTimestamp();
        var clock=new LocalStaminaClock(account.OwnerGuid,account.Epoch,actor.Id,weak.Id,now);
        if(prior!=null&&prior.Owner==clock.Owner&&prior.Epoch==clock.Epoch&&prior.Actor==clock.Actor
            &&prior.Weakness==weak.Id&&prior.From<=now)clock=prior;
        int elapsed=(int)Math.Min(weak.Seconds,time.GetElapsedTime(clock.From,now).TotalSeconds);
        int left=weak.Seconds-elapsed;
        // 先判自然恢复，恰逢到期的点击不扣金币或次数。
        if(tick&&left>0&&elapsed<10)return Reply(0,clock==prior?null:clock);
        bool use=!tick&&left>0;
        try
        {
            var at=time.GetUtcNow();
            var assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            var plan=use?Plan(account,assets,command.Mode==1,at):null;
            if(use&&plan==null)return Reply(22);
            var next=plan?.Character??actor with {Gameplay=actor.Gameplay with
                {Weakness=left==0?null:weak with {Seconds=left}}};
            var write=plan==null?await store.PrepareGameplayChangeAsync(account,assets,next,assets,token)
                :await store.PrepareStaminaAsync(account,assets,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,next,plan?.Assets??assets);
                var saved=next.Gameplay.Weakness==null?LocalStaminaClock.Empty
                    :clock with {From=clock.From+elapsed*time.TimestampFrequency};
                var success=new CommandEffect("LocalStamina",new LocalStaminaOutcome(!tick&&!use?(ushort)19:(ushort)0,
                    saved,write.ProposedAccount,write.ProposedAssets));
                return new("LocalStamina",Prepared:new LocalDungeonPreparedEffect(write,success,Reply(18)));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException){return Reply(use&&command.Mode==1?(ushort)126:(ushort)18);}
        catch(Exception ex) when(ex is LocalEntryLeaseException or LocalEntryPersistenceException or NotSupportedException)
        {return Reply(18);}
    }
}
